using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    protected override async Task<GubbTestListViewResizeResult> ResizeListViewFirstColumnCoreAsync(string id,
        GubbTestControlState expected, long identity, long attachment, double targetWidth,
        ActionAttempt attempt, CancellationToken token)
    {
        const double startWidth = 270;
        const double neighbourWidth = 220;
        const string caption = "Name";
        var target = new TestingListViewResizeTarget(identity, attachment, 0, caption,
            startWidth, neighbourWidth, targetWidth);

        TestingObservation initial = await ObserveListViewResizeAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingListViewResizeAdmission initialAdmission = RequireListViewResizeAdmission(initial, expected, target);
        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation candidate = await ObserveListViewResizeAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingListViewResizeAdmission admission = RequireListViewResizeAdmission(candidate, expected, target);
        if (initial.Window is not { } initialWindow || initial.Wayland is not { } initialWayland ||
            candidate.Window is not { } window || candidate.Wayland is not { } wayland ||
            initialWindow.Id != window.Id || initialWayland.Geometry != wayland.Geometry ||
            !SameListViewResizeAdmission(initialAdmission, admission))
            throw new InvalidOperationException("The ListView divider or its authenticated window changed during pointer calibration.");

        (int startInputX, int startInputY) = map.ToInput(admission.StartX!.Value, admission.StartY!.Value, wayland.Geometry);
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(startInputX, startInputY,
            wayland, wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { Id: var movedWindowId, PointerX: { } startX, PointerY: { } startY },
                Wayland: { } movedWayland } || movedWindowId != window.Id ||
            Math.Abs(startX - admission.StartX.Value) > 1 || Math.Abs(startY - admission.StartY.Value) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted ListView divider.");

        TestingObservation exactInput = await ObserveAsync(new TestingRequest { AfterInputSequence = movedWayland.InputSequence },
            attempt, token).ConfigureAwait(false);
        if (ReadBatch(exactInput, movedWayland.InputSequence).Length != 0 ||
            exactInput is not { Status: "ok", Window: { } exactWindow, Wayland: { } exactWayland } ||
            exactWindow.Id != window.Id || exactWindow.KeyboardFocused != true || exactWindow.InputBlocked ||
            exactWindow.PointerX != startX || exactWindow.PointerY != startY || exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or pointer changed before the ListView divider press.");

        TestingListViewResizeTarget realisedTarget = target with { ExpectedStartX = startX, ExpectedStartY = startY };
        TestingObservation exact = await ObserveListViewResizeAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
        TestingListViewResizeAdmission exactAdmission = RequireListViewResizeAdmission(exact, expected, realisedTarget);
        if (exact.Window?.Id != window.Id || exact.Window.KeyboardFocused != true || exact.Window.InputBlocked ||
            exact.Window.PointerX != startX || exact.Window.PointerY != startY ||
            exact.Wayland?.Geometry != movedWayland.Geometry || exact.Wayland.InputSequence != movedWayland.InputSequence ||
            Math.Abs(exactAdmission.StartX!.Value - startX) > 1 || Math.Abs(exactAdmission.StartY!.Value - startY) > 1)
            throw new InvalidOperationException("The exact ListView divider changed before pointer input.");

        var confirmedEvents = new List<GubbTestWaylandEvent>();
        var evidence = new GubbTestWaylandInput("unconfirmed", movedWayland.InputSequence, 0x110, ToEvent(motion), []);
        Exception? failure = null;
        long? operationIdentity = null;
        try
        {
            Update(attempt, step => step with { Phase = "local Linux ListView divider down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(movedWayland);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(movedWayland, startX, startY, evidence, "pointer-button", attempt, token,
                [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);

            TestingListViewResizeAdmission captured = await WaitForListViewResizeCaptureAsync(id, realisedTarget,
                expected, requireTargetWidth: false, operationIdentity: null, attempt, token).ConfigureAwait(false);
            operationIdentity = captured.OperationIdentity ??
                throw new InvalidOperationException("The ListView did not report its active divider operation.");

            TestingWaylandObservation capturedWayland = _wayland ?? movedWayland;
            (int endInputX, int endInputY) = map.ToInput(admission.EndX!.Value, admission.EndY!.Value, capturedWayland.Geometry);
            (TestingObservation atEnd, TestingWaylandInputReceipt _) = await MoveAndObserveAsync(endInputX, endInputY,
                capturedWayland, capturedWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
            if (atEnd is not { Status: "ok", Window: { Id: var endWindowId, PointerX: { } endX, PointerY: { } endY },
                    Wayland: { } endWayland } || endWindowId != window.Id ||
                Math.Abs(endX - admission.EndX.Value) > 1 || Math.Abs(endY - admission.EndY.Value) > 1)
                throw new InvalidOperationException("The Wayland pointer did not reach the admitted ListView destination.");

            TestingListViewResizeTarget endTarget = realisedTarget with
            {
                ContinueCapture = true,
                ExpectedEndX = endX,
                ExpectedEndY = endY,
                ExpectedOperationIdentity = operationIdentity
            };
            _ = await WaitForListViewResizeCaptureAsync(id, endTarget, expected, requireTargetWidth: true,
                operationIdentity, attempt, token).ConfigureAwait(false);

            TestingObservation exactEndInput = await ObserveAsync(new TestingRequest { AfterInputSequence = endWayland.InputSequence },
                attempt, token).ConfigureAwait(false);
            if (ReadBatch(exactEndInput, endWayland.InputSequence).Length != 0 ||
                exactEndInput is not { Status: "ok", Window: { } exactEndWindow, Wayland: { } exactEndWayland } ||
                exactEndWindow.Id != window.Id || exactEndWindow.KeyboardFocused != true || !exactEndWindow.InputBlocked ||
                exactEndWindow.PointerX != endX || exactEndWindow.PointerY != endY || exactEndWayland.Geometry != endWayland.Geometry)
                throw new InvalidOperationException("The authenticated Wayland surface or captured pointer changed before the ListView release.");

            evidence = evidence with { AfterSequence = exactEndWayland.InputSequence };
            Update(attempt, step => step with { Phase = "local Linux ListView divider up" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(exactEndWayland);
                input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
            await ConfirmInputAsync(exactEndWayland, null, null, evidence, "pointer-button", attempt, token,
                [(0x110, false)], cumulativeEvents: confirmedEvents, allowBlockedAtAdmission: true).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (input.IsPointerButtonDown)
            {
                try
                {
                    lock (InputGate)
                        input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (operationIdentity is not { } operation)
            throw new InvalidOperationException("The ListView divider release has no matching capture operation.");

        TestingListViewResizeTarget releaseTarget = realisedTarget with
        {
            ExpectRelease = true,
            ExpectedOperationIdentity = operation
        };
        TestingListViewResizeAdmission released = await WaitForListViewResizeReleaseAsync(id, releaseTarget,
            expected, operation, attempt, token).ConfigureAwait(false);
        return new GubbTestListViewResizeResult(released.CurrentWidth, released.CurrentNeighbourWidth,
            Math.Max(1, wayland.Geometry.BufferScale));
    }

    private async Task<TestingObservation> ObserveListViewResizeAsync(string id, TestingListViewResizeTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = target
        }, attempt, token, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support exact ListView divider admission.");
        return observation;
    }

    private static TestingListViewResizeAdmission RequireListViewResizeAdmission(TestingObservation observation,
        GubbTestControlState expected, TestingListViewResizeTarget target)
    {
        if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0 },
                Element: { Kind: "ListView", Enabled: true, Visible: true },
                ControlState: { } state, ControlState.ListViewResizeAction: { Status: "ok", Admitted: true } action,
                Wayland: { KeyboardEntered: true } } ||
            state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
            state.WindowId != expected.WindowId || state.WindowRevision != observation.Window!.Revision ||
            action.Identity != expected.Identity || action.Attachment != expected.Attachment || action.ColumnIndex != 0 ||
            action.ColumnCaption != "Name" || action.StartWidth != 270 || action.NeighbourWidth != 220 ||
            action.TargetWidth != target.TargetWidth || action.HeaderBounds is not { Width: > 0, Height: > 0 } ||
            action.HeaderClip is not { Width: > 0, Height: > 0 } || action.StartX is not { } startX || !double.IsFinite(startX) ||
            action.StartY is not { } startY || !double.IsFinite(startY) || action.EndX is not { } endX || !double.IsFinite(endX) ||
            action.EndY is not { } endY || !double.IsFinite(endY))
            throw new InvalidOperationException($"The ListView divider was not admitted for its current owner and committed geometry. {observation.ControlState?.ListViewResizeAction?.Detail ?? observation.Detail ?? "No pointer event was sent."}");
        return action;
    }

    private async Task<TestingListViewResizeAdmission> WaitForListViewResizeCaptureAsync(string id,
        TestingListViewResizeTarget expectedTarget, GubbTestControlState expected, bool requireTargetWidth,
        long? operationIdentity, ActionAttempt attempt, CancellationToken token)
    {
        TestingListViewResizeTarget continuation = expectedTarget with
        {
            ContinueCapture = true,
            ExpectTargetWidth = requireTargetWidth,
            ExpectedStartX = expectedTarget.ExpectedStartX,
            ExpectedStartY = expectedTarget.ExpectedStartY,
            ExpectedOperationIdentity = operationIdentity
        };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveListViewResizeAsync(id, continuation, attempt, token).ConfigureAwait(false);
            if (observation.ControlState?.ListViewResizeAction?.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, InputBlocked: true, KeyboardFocused: true },
                    Element: { Kind: "ListView", Enabled: true, Visible: true },
                    ControlState: { } state, ControlState.ListViewResizeAction: { Status: "captured", Admitted: true } action,
                    Wayland: { KeyboardEntered: true } } || state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
                state.WindowId != expected.WindowId || action.Identity != expected.Identity || action.Attachment != expected.Attachment ||
                action.OperationIdentity is not { } operation || operationIdentity is { } wanted && operation != wanted ||
                action.ColumnIndex != 0 || action.ColumnCaption != "Name" || action.CurrentNeighbourWidth != expectedTarget.NeighbourWidth ||
                action.CurrentWidth != (requireTargetWidth ? expectedTarget.TargetWidth : expectedTarget.StartWidth))
                throw new InvalidOperationException($"The exact ListView divider did not retain its native capture. {observation.ControlState?.ListViewResizeAction?.Detail ?? observation.Detail}");
            return action;
        }
    }

    private async Task<TestingListViewResizeAdmission> WaitForListViewResizeReleaseAsync(string id,
        TestingListViewResizeTarget target, GubbTestControlState expected, long operation,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingListViewResizeTarget releaseTarget = target with { ExpectedOperationIdentity = operation };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveListViewResizeAsync(id, releaseTarget, attempt, token).ConfigureAwait(false);
            if (observation.ControlState?.ListViewResizeAction?.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is { Status: "ok", Window: { Host: "Wayland", Handle: 0, InputBlocked: false, KeyboardFocused: true },
                    ControlState: { } state, ControlState.ListViewResizeAction: { Status: "released", Admitted: true } action,
                    Wayland: { KeyboardEntered: true } } && state.Identity == expected.Identity && state.Attachment == expected.Attachment &&
                state.WindowId == expected.WindowId && action.OperationIdentity == operation && action.CurrentWidth == target.TargetWidth &&
                action.CurrentNeighbourWidth == target.NeighbourWidth)
                return action;
            throw new InvalidOperationException($"The exact ListView resize release was not acknowledged. {observation.ControlState?.ListViewResizeAction?.Detail ?? observation.Detail}");
        }
    }

    private static bool SameListViewResizeAdmission(TestingListViewResizeAdmission first,
        TestingListViewResizeAdmission second) => first.Identity == second.Identity && first.Attachment == second.Attachment &&
        first.ColumnIndex == second.ColumnIndex && first.ColumnCaption == second.ColumnCaption &&
        first.StartWidth == second.StartWidth && first.NeighbourWidth == second.NeighbourWidth &&
        first.TargetWidth == second.TargetWidth && first.HeaderBounds == second.HeaderBounds && first.HeaderClip == second.HeaderClip &&
        first.StartX == second.StartX && first.StartY == second.StartY && first.EndX == second.EndX && first.EndY == second.EndY;
}
