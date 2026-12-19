using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    private const string ToolTipProtocol = TestingProtocol.ToolTipProtocolName;
    private const string ToolTipTargetId = "change-inactive";

    protected override async Task<GubbTestToolTipProofTarget> RunToolTipProofCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation discovery = await ObserveToolTipAsync(null, null, null, attempt, token).ConfigureAwait(false);
        if (discovery is not { Status: "ok", ToolTipProtocol: ToolTipProtocol,
                Window: { Host: "Wayland", Handle: 0 } window,
                Element: { Id: ToolTipTargetId, Enabled: true, Visible: true,
                    HitX: { } hitX, HitY: { } hitY } element,
                ToolTip: { Admitted: true } initial })
            throw new InvalidOperationException($"The exact Wayland Quote tool-tip target has no current hit admission. {discovery.Detail}");
        if (initial.ElementIdentity <= 0 || initial.Attachment <= 0 || initial.GeometryRevision <= 0)
            throw new InvalidDataException("The tool-tip target did not return a positive identity, attachment and geometry revision.");
        var pin = new TestingToolTipTarget(initial.ElementIdentity, initial.Attachment, initial.GeometryRevision);

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation current = await ObserveToolTipAsync(null, null, pin, attempt, token).ConfigureAwait(false);
        if (current is not { Status: "ok", Window: { } currentWindow,
                Element: { Id: ToolTipTargetId, Enabled: true, Visible: true, HitX: { } currentHitX, HitY: { } currentHitY } currentElement,
                ToolTip: { Admitted: true } currentState } || !SamePopupWindow(window, currentWindow) ||
            !SameToolTipPin(initial, currentState))
            throw new InvalidOperationException("The registered tool-tip target changed during Wayland pointer calibration.");

        TestingWaylandObservation wayland = current.Wayland ??
            throw new InvalidDataException("Wayland authentication was absent from the tool-tip target.");
        (int inputX, int inputY) = map.ToInput(currentHitX, currentHitY, wayland.Geometry);
        if (_lastPointer == (inputX, inputY))
        {
            if (currentElement.Left is not { } left || currentElement.Top is not { } top ||
                currentElement.Width is not { } width || width <= 0 ||
                currentElement.Height is not { } height || height <= 0)
                throw new InvalidOperationException("The tooltip hit already matches the pointer and has no bounded alternate point.");
            double alternateX = left + width * 0.25;
            double alternateY = top + height * 0.5;
            (inputX, inputY) = map.ToInput(alternateX, alternateY, wayland.Geometry);
            if (_lastPointer == (inputX, inputY))
                throw new InvalidOperationException("The bounded alternate tooltip point maps to the current pointer position.");
            currentHitX = alternateX;
            currentHitY = alternateY;
        }

        Update(attempt, step => step with
        {
            Phase = "move to exact registered Wayland tool-tip target",
            ElementIdentity = pin.ElementIdentity,
            ElementAttachment = pin.Attachment,
            ElementRevision = pin.GeometryRevision,
            ElementWindowId = currentWindow.Id,
            LogicalHitX = currentHitX,
            LogicalHitY = currentHitY
        });
        (TestingObservation moved, _) = await MoveAndObserveAsync(inputX, inputY, wayland,
            wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow,
                Wayland: { PointerEntered: true } movedWayland } || !SamePopupWindow(currentWindow, movedWindow) ||
            movedWindow.KeyboardFocused != true || movedWindow.InputBlocked ||
            movedWindow.PointerX is not { } actualX || movedWindow.PointerY is not { } actualY ||
            Math.Abs(actualX - currentHitX) > 1 || Math.Abs(actualY - currentHitY) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the registered tool-tip target.");

        TestingObservation exact = await ObserveToolTipAsync(actualX, actualY, pin, attempt, token).ConfigureAwait(false);
        TestingObservation inputCheck = await ObserveAsync(new TestingRequest { AfterInputSequence = movedWayland.InputSequence },
            attempt, token).ConfigureAwait(false);
        if (ReadBatch(inputCheck, movedWayland.InputSequence).Length != 0 ||
            exact is not { Status: "ok", Window: { } exactWindow, Wayland: { PointerEntered: true } exactWayland,
                Element: { Id: ToolTipTargetId } exactElement, ToolTip: { Admitted: true } exactState } ||
            !SamePopupWindow(movedWindow, exactWindow) || exactWindow.PointerX != actualX || exactWindow.PointerY != actualY ||
            exactWayland.Geometry != movedWayland.Geometry ||
            exactElement.Left != currentElement.Left || exactElement.Top != currentElement.Top ||
            exactElement.Width != currentElement.Width || exactElement.Height != currentElement.Height ||
            !SameToolTipPin(initial, exactState) ||
            inputCheck is not { Status: "ok", Window: { } inputWindow, Wayland: { PointerEntered: true } inputWayland } ||
            ReadBatch(inputCheck, movedWayland.InputSequence).Length != 0 ||
            !SamePopupWindow(exactWindow, inputWindow) || inputWindow.PointerX != actualX || inputWindow.PointerY != actualY ||
            inputWayland.Geometry != movedWayland.Geometry || inputWayland.InputSequence != movedWayland.InputSequence)
            throw new InvalidOperationException("The exact Wayland tool-tip hit changed before its appearance was observed.");

        Update(attempt, step => step with { Status = "pointer-move-confirmed" });
        TestingToolTipAppearance baseline = await WaitForToolTipAppearanceAsync(actualX, actualY, pin,
            "#181818", "#FFF8DC", expectedGeneration: null, attempt, token).ConfigureAwait(false);
        TestingToolTipAppearance theme = await WaitForToolTipAppearanceAsync(actualX, actualY, pin,
            "#FFFFFF", "#0057FF", baseline.Generation, attempt, token).ConfigureAwait(false);
        TestingToolTipAppearance author = await WaitForToolTipAppearanceAsync(actualX, actualY, pin,
            "#FF00FF", "#FFFF00", baseline.Generation, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "complete",
            Status = "style-refreshed",
            ObservedText = CleanNullable($"generation={baseline.Generation}; baseline={baseline.Foreground}/{baseline.Background}; " +
                $"theme={theme.Foreground}/{theme.Background}; author={author.Foreground}/{author.Background}")
        });
        return new GubbTestToolTipProofTarget(pin, actualX, actualY, window);
    }

    protected override async Task WaitForToolTipTargetRemovalCoreAsync(GubbTestToolTipProofTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation removed = await ObserveToolTipAsync(null, null, null, attempt, token,
                allowStale: true).ConfigureAwait(false);
            if (removed.Status == "missing") break;
            if (removed.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Tool-tip target removal returned '{removed.Status}'. {removed.Detail}");
            if (removed.Status == "ok" &&
                (removed.ToolTip is not { } state || !SameToolTipPin(target.Pin, state) ||
                 removed.Window is not { Host: "Wayland", Handle: 0 } window || !SamePopupWindow(target.Window, window)))
                throw new InvalidOperationException("The tool-tip target or owning Wayland window changed before removal.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { Phase = "complete", Status = "missing", ObservedText = "tool-tip=null" });
    }

    protected override async Task RefuseStaleToolTipTargetCoreAsync(GubbTestToolTipProofTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation stale = await ObserveToolTipAsync(target.LogicalX, target.LogicalY, target.Pin,
            attempt, token, allowStale: true).ConfigureAwait(false);
        if (stale.Status != "stale" || stale.ToolTipProtocol != ToolTipProtocol || stale.ToolTip is not null ||
            attempt.Step.AttemptedInputEvents != 0 || attempt.Step.InsertedInputEvents != 0)
            throw new InvalidDataException("The stale tool-tip pin did not refuse after target removal without input.");
        Update(attempt, step => step with { Phase = "complete", Status = "stale", ObservedText = "pinned=stale; attempted=0; inserted=0" });
    }

    private async Task<TestingToolTipAppearance> WaitForToolTipAppearanceAsync(double x, double y,
        TestingToolTipTarget pin, string foreground, string background, long? expectedGeneration,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveToolTipAsync(x, y, pin, attempt, token).ConfigureAwait(false);
            if (observation is not { Status: "ok", ToolTip: { Admitted: true } state } ||
                !SameToolTipPin(pin, state))
                throw new InvalidOperationException($"The pinned Wayland tooltip changed before {foreground}/{background} appeared.");
            if (state.Appearance is { } appearance &&
                string.Equals(appearance.Foreground, foreground, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(appearance.Background, background, StringComparison.OrdinalIgnoreCase))
            {
                if (appearance.Generation <= 0 || expectedGeneration is long generation && appearance.Generation != generation)
                    throw new InvalidDataException("The tooltip overlay generation changed during its in-place style refresh.");
                return appearance;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ObserveToolTipAsync(double? x, double? y, TestingToolTipTarget? pin,
        ActionAttempt attempt, CancellationToken token, bool allowStale = false)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(ToolTipTargetId, x, y)
        {
            ToolTipProtocol = ToolTipProtocol,
            ToolTipTarget = pin
        }, attempt, token, recordText: false, allowStale: allowStale, allowBlocked: true).ConfigureAwait(false);
        if (observation.ToolTipProtocol != ToolTipProtocol)
            throw new NotSupportedException("The application host does not support the opted-in tool-tip proof protocol.");
        return observation;
    }

    private static bool SameToolTipPin(TestingToolTipState expected, TestingToolTipState actual) =>
        expected.ElementIdentity == actual.ElementIdentity && expected.Attachment == actual.Attachment &&
        expected.GeometryRevision == actual.GeometryRevision;

    private static bool SameToolTipPin(TestingToolTipTarget expected, TestingToolTipState actual) =>
        expected.ElementIdentity == actual.ElementIdentity && expected.Attachment == actual.Attachment &&
        expected.GeometryRevision == actual.GeometryRevision;
}
