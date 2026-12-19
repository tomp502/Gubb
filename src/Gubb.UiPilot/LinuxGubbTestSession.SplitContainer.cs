using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    protected override async Task<GubbTestSplitContainerState> ResizeSplitContainerDividerCoreAsync(string id,
        GubbTestControlState expected, long identity, long attachment, double targetFirstSize,
        ActionAttempt attempt, CancellationToken token)
    {
        GubbTestSplitContainerState before = expected.SplitContainer ??
            throw new InvalidOperationException("The exact SplitContainer has no committed divider state.");
        TestingSplitDividerTarget target = CreateSplitDividerTarget(identity, attachment, targetFirstSize, before);
        TestingObservation initial = await ObserveSplitDividerAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingSplitDividerAdmission initialAdmission = RequireSplitDividerAdmission(initial, expected, target);

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation candidate = await ObserveSplitDividerAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingSplitDividerAdmission admission = RequireSplitDividerAdmission(candidate, expected, target);
        if (initial.Window is not { } initialWindow || initial.Wayland is not { } initialWayland ||
            candidate.Window is not { } window || candidate.Wayland is not { } wayland ||
            window.Id != initialWindow.Id || wayland.Geometry != initialWayland.Geometry ||
            !SameSplitDividerAdmission(initialAdmission, admission))
            throw new InvalidOperationException("The SplitContainer divider changed during pointer calibration.");

        (int startInputX, int startInputY) = map.ToInput(admission.StartX!.Value, admission.StartY!.Value, wayland.Geometry);
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(startInputX, startInputY,
            wayland, wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { Id: var movedWindowId, PointerX: { } startX, PointerY: { } startY },
                Wayland: { } movedWayland } || movedWindowId != window.Id ||
            Math.Abs(startX - admission.StartX.Value) > 1 || Math.Abs(startY - admission.StartY.Value) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted SplitContainer divider.");

        TestingSplitDividerTarget startTarget = target with { ExpectedStartX = startX, ExpectedStartY = startY };
        TestingObservation exactInput = await ObserveAsync(new TestingRequest
            { AfterInputSequence = movedWayland.InputSequence }, attempt, token).ConfigureAwait(false);
        if (ReadBatch(exactInput, movedWayland.InputSequence).Length != 0 ||
            exactInput is not { Status: "ok", Window: { } exactWindow, Wayland: { } exactWayland } ||
            exactWindow.Id != window.Id || exactWindow.KeyboardFocused != true || exactWindow.InputBlocked ||
            exactWindow.PointerX != startX || exactWindow.PointerY != startY ||
            exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or pointer changed before the SplitContainer divider press.");

        TestingObservation exactStart = await ObserveSplitDividerAsync(id, startTarget, attempt, token).ConfigureAwait(false);
        TestingSplitDividerAdmission realised = RequireSplitDividerAdmission(exactStart, expected, startTarget);
        if (exactStart.Window?.Id != window.Id || exactStart.Wayland?.Geometry != movedWayland.Geometry ||
            exactStart.Window?.PointerX != startX || exactStart.Window?.PointerY != startY ||
            exactStart.Wayland?.InputSequence != movedWayland.InputSequence ||
            exactStart.Window.KeyboardFocused != true || exactStart.Window.InputBlocked)
            throw new InvalidOperationException("The SplitContainer divider changed before pointer input.");

        TestingSplitDividerTarget dragTarget = startTarget with
        {
            ExpectedEndX = realised.EndX,
            ExpectedEndY = realised.EndY
        };
        var confirmedEvents = new List<GubbTestWaylandEvent>();
        var evidence = new GubbTestWaylandInput("unconfirmed", movedWayland.InputSequence, 0x110,
            ToEvent(motion), []);
        Exception? failure = null;
        long? operationIdentity = null;
        try
        {
            Update(attempt, step => step with { Phase = "local Linux SplitContainer divider down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(movedWayland);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(movedWayland, startX, startY, evidence, "pointer-button", attempt, token,
                [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);

            TestingSplitDividerAdmission captured = await WaitForSplitDividerCaptureAsync(id, dragTarget, expected,
                operationIdentity: null, requireTargetSize: false, attempt, token).ConfigureAwait(false);
            operationIdentity = captured.OperationIdentity ??
                throw new InvalidOperationException("The SplitContainer did not report its active divider operation.");

            TestingWaylandObservation capturedWayland = _wayland ?? movedWayland;
            (int endInputX, int endInputY) = map.ToInput(captured.EndX!.Value, captured.EndY!.Value, capturedWayland.Geometry);
            Update(attempt, step => step with { Phase = "move the captured SplitContainer divider" });
            (TestingObservation atEnd, TestingWaylandInputReceipt _) = await MoveAndObserveAsync(endInputX, endInputY,
                capturedWayland, capturedWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
            if (atEnd is not { Status: "ok", Window: { Id: var endWindowId, PointerX: { } endX, PointerY: { } endY },
                    Wayland: { } endWayland } || endWindowId != window.Id ||
                Math.Abs(endX - captured.EndX.Value) > 1 || Math.Abs(endY - captured.EndY.Value) > 1)
                throw new InvalidOperationException("The Wayland pointer did not reach the admitted SplitContainer destination.");

            TestingObservation exactEndInput = await ObserveAsync(new TestingRequest
                { AfterInputSequence = endWayland.InputSequence }, attempt, token).ConfigureAwait(false);
            if (ReadBatch(exactEndInput, endWayland.InputSequence).Length != 0 ||
                exactEndInput is not { Status: "ok", Window: { } exactEndWindow, Wayland: { } exactEndWayland } ||
                exactEndWindow.Id != window.Id || exactEndWindow.KeyboardFocused != true ||
                exactEndWindow.InputBlocked != true || exactEndWindow.PointerX != endX || exactEndWindow.PointerY != endY ||
                exactEndWayland.Geometry != endWayland.Geometry)
                throw new InvalidOperationException("The authenticated Wayland surface or captured pointer changed before the SplitContainer release.");

            double availableSize = before.Orientation == "left-right"
                ? before.Bounds.Width - before.DividerThickness - before.MinimumSecondSize
                : before.Bounds.Height - before.DividerThickness - before.MinimumSecondSize;
            double projectedSize = before.FirstSize + (before.Orientation == "left-right"
                ? endX - startX
                : endY - startY);
            double realisedSize = Math.Clamp(projectedSize, before.MinimumFirstSize, availableSize);
            if (Math.Abs(realisedSize - before.FirstSize) < 1e-6 ||
                Math.Abs(realisedSize - targetFirstSize) > 1)
                throw new InvalidOperationException("The projected SplitContainer divider destination is outside its committed range or differs from the requested size by more than one logical pixel.");

            dragTarget = dragTarget with
            {
                TargetFirstSize = realisedSize,
                ExpectedEndX = endX,
                ExpectedEndY = endY
            };
            Update(attempt, step => step with { LogicalHitX = endX, LogicalHitY = endY });

            TestingSplitDividerTarget endTarget = dragTarget with
            {
                ContinueCapture = true,
                ExpectedOperationIdentity = operationIdentity,
                ExpectedEndX = endX,
                ExpectedEndY = endY
            };
            _ = await WaitForSplitDividerCaptureAsync(id, endTarget, expected, operationIdentity,
                requireTargetSize: true, attempt, token).ConfigureAwait(false);

            TestingWaylandObservation beforeUp = _wayland ?? endWayland;
            evidence = evidence with { AfterSequence = beforeUp.InputSequence };
            Update(attempt, step => step with { Phase = "local Linux SplitContainer divider up" });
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
            throw new InvalidOperationException("The SplitContainer divider release has no matching capture operation.");

        TestingSplitDividerTarget releaseTarget = dragTarget with
        {
            ExpectRelease = true,
            ExpectedOperationIdentity = operation
        };
        _ = await WaitForSplitDividerReleaseAsync(id, releaseTarget, expected, window, attempt, token).ConfigureAwait(false);
        TestingObservation final = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, attempt, token, recordText: false).ConfigureAwait(false);
        if (final is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, Id: var finalWindowId },
                Element: { Kind: "SplitContainer" }, ControlState: { } finalControl,
                ControlState.SplitContainer: { } rawFinalSplit } ||
            finalWindowId != expected.WindowId || finalControl.Identity != identity ||
            finalControl.Attachment != attachment || finalControl.WindowId != expected.WindowId ||
            Math.Abs(rawFinalSplit.FirstSize - dragTarget.TargetFirstSize) > 1e-6 || rawFinalSplit.CaptureActive)
            throw new InvalidOperationException("The SplitContainer disappeared before its final divider state was read.");
        return ValidateSplitContainerState("SplitContainer", rawFinalSplit) ??
            throw new InvalidOperationException("The final SplitContainer divider state is malformed.");
    }

    private async Task<TestingObservation> ObserveSplitDividerAsync(string id, TestingSplitDividerTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            SplitDividerTarget = target
        }, attempt, token, allowAmbiguous: true, allowBlocked: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support exact SplitContainer divider admission.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException($"SplitContainer ID '{id}' is ambiguous; no pointer event was sent. {observation.Detail}");
        return observation;
    }

    private static TestingSplitDividerTarget CreateSplitDividerTarget(long identity, long attachment,
        double targetFirstSize, GubbTestSplitContainerState state) =>
        new(identity, attachment, state.Orientation, state.FirstSize, targetFirstSize)
        {
            DividerIdentity = state.DividerIdentity,
            DividerAttachment = state.DividerAttachment,
            FirstPaneIdentity = state.FirstPaneIdentity,
            FirstPaneAttachment = state.FirstPaneAttachment,
            SecondPaneIdentity = state.SecondPaneIdentity,
            SecondPaneAttachment = state.SecondPaneAttachment
        };

    private static TestingSplitDividerAdmission RequireSplitDividerAdmission(TestingObservation observation,
        GubbTestControlState expected, TestingSplitDividerTarget target)
    {
        if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false },
                Wayland: { KeyboardEntered: true }, Element: { Kind: "SplitContainer", Enabled: true, Visible: true },
                ControlState: { } state, ControlState.SplitDividerAction: { Status: "ok", Admitted: true } admission } ||
            state.Identity != target.Identity || state.Attachment != target.Attachment ||
            state.WindowId != expected.WindowId || state.WindowRevision != observation.Window!.Revision ||
            admission.Identity != target.Identity || admission.Attachment != target.Attachment ||
            admission.Orientation != target.Orientation || admission.StartX is not { } startX || !double.IsFinite(startX) ||
            admission.StartY is not { } startY || !double.IsFinite(startY) ||
            admission.EndX is not { } endX || !double.IsFinite(endX) ||
            admission.EndY is not { } endY || !double.IsFinite(endY) ||
            observation.Window?.Id != expected.WindowId || observation.ControlState.SplitContainer is not { } split ||
            split.Orientation != target.Orientation || split.DividerIdentity != target.DividerIdentity ||
            split.DividerAttachment != target.DividerAttachment || split.FirstPaneIdentity != target.FirstPaneIdentity ||
            split.FirstPaneAttachment != target.FirstPaneAttachment || split.SecondPaneIdentity != target.SecondPaneIdentity ||
            split.SecondPaneAttachment != target.SecondPaneAttachment ||
            split.DividerBounds != admission.Bounds || split.DividerClipBounds != admission.ClipBounds)
            throw new InvalidOperationException($"The SplitContainer divider was not admitted for its current owner and committed geometry. {observation.ControlState?.SplitDividerAction?.Detail ?? observation.Detail ?? "No pointer event was sent."}");
        return admission;
    }

    private async Task<TestingSplitDividerAdmission> WaitForSplitDividerCaptureAsync(string id,
        TestingSplitDividerTarget expectedTarget, GubbTestControlState expected, long? operationIdentity,
        bool requireTargetSize, ActionAttempt attempt, CancellationToken token)
    {
        TestingSplitDividerTarget continuation = expectedTarget with
        {
            ContinueCapture = true,
            ExpectedOperationIdentity = operationIdentity
        };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveSplitDividerAsync(id, continuation, attempt, token).ConfigureAwait(false);
            if (observation.ControlState?.SplitDividerAction?.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: true },
                    Element: { Kind: "SplitContainer", Enabled: true, Visible: true },
                    ControlState: { } state, ControlState.SplitDividerAction: { Status: "captured", Admitted: true } action,
                    Wayland: { KeyboardEntered: true } } ||
                state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
                state.WindowId != expected.WindowId || action.Identity != expected.Identity ||
                action.Attachment != expected.Attachment || action.OperationIdentity is not { } operation ||
                operationIdentity is { } wantedOperation && operation != wantedOperation ||
                requireTargetSize && Math.Abs(action.CurrentFirstSize - expectedTarget.TargetFirstSize) > 1e-6)
                throw new InvalidOperationException($"The exact SplitContainer divider did not retain its native capture. {observation.ControlState?.SplitDividerAction?.Detail ?? observation.Detail}");
            return action;
        }
    }

    private async Task<TestingSplitDividerAdmission> WaitForSplitDividerReleaseAsync(string id,
        TestingSplitDividerTarget target, GubbTestControlState expected, TestingWindow expectedWindow,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveSplitDividerAsync(id, target, attempt, token).ConfigureAwait(false);
            if (observation.ControlState?.SplitDividerAction?.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false },
                    ControlState: { } state, ControlState.SplitDividerAction: { Status: "released", Admitted: true } action,
                    Wayland: { KeyboardEntered: true } } ||
                observation.Window.Id != expectedWindow.Id || state.Identity != expected.Identity ||
                state.Attachment != expected.Attachment || state.WindowId != expected.WindowId ||
                action.OperationIdentity != target.ExpectedOperationIdentity ||
                Math.Abs(action.CurrentFirstSize - target.TargetFirstSize) > 1e-6)
                throw new InvalidOperationException($"The exact SplitContainer divider release was not acknowledged. {observation.ControlState?.SplitDividerAction?.Detail ?? observation.Detail}");
            return action;
        }
    }

    private static bool SameSplitDividerAdmission(TestingSplitDividerAdmission first,
        TestingSplitDividerAdmission second) => first.Identity == second.Identity &&
        first.Attachment == second.Attachment && first.Orientation == second.Orientation &&
        first.CurrentFirstSize == second.CurrentFirstSize && first.TargetFirstSize == second.TargetFirstSize &&
        first.Bounds == second.Bounds && first.ClipBounds == second.ClipBounds &&
        first.StartX == second.StartX && first.StartY == second.StartY &&
        first.EndX == second.EndX && first.EndY == second.EndY;
}
