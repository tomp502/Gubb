using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    protected override async Task ClickTabActionCoreAsync(string id, string? dialogToken,
        TestingTabActionTarget target, string windowId, ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null) throw new NotSupportedException("Typed TabView actions require one ordinary Win32 window.");
        nint targetWindow = TargetWindow(null);
        if (_initialWindow is not { } initialWindow || initialWindow.Id != windowId ||
            targetWindow != (nint)initialWindow.Handle)
            throw new InvalidOperationException("The TabView locator belongs to a replaced window; no input was sent.");

        TestingObservation candidate = await ObserveTabActionAsync(id, target, attempt, token).ConfigureAwait(false);
        if (!IsAdmitted(candidate))
            throw Refused(candidate, "The TabView action target is stale, hidden, disabled, clipped or blocked; no input was sent.");
        TestingTabActionGeometry geometry = candidate.TabAction!.Action!.Geometry!;
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            target.X, target.Y);
        TestingTabActionTarget mappedTarget = target with { X = point.LogicalX, Y = point.LogicalY };
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with { Phase = "recheck exact TabView action before pointer movement" });
        TestingObservation beforeMove = await ObserveTabActionAsync(id, mappedTarget, attempt, token).ConfigureAwait(false);
        if (!IsAdmitted(beforeMove) || !SameActionGeometry(geometry, beforeMove.TabAction!.Action!.Geometry) ||
            beforeMove.TabAction.Action.Geometry!.HitX != mappedTarget.X || beforeMove.TabAction.Action.Geometry.HitY != mappedTarget.Y ||
            !SameGeometry(candidate.Window!, beforeMove.Window!))
            throw Refused(beforeMove, "The TabView action changed before pointer movement; no click was sent.");
        point = Win32TestDesktop.GetClickPoint(beforeMove.Window!, processId, mappedTarget.X, mappedTarget.Y);

        Update(attempt, step => step with { Phase = "move pointer to exact TabView generated button hit" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null) != targetWindow || Win32TestDesktop.GetClickPoint(beforeMove.Window!, processId,
                    mappedTarget.X, mappedTarget.Y) != point)
                throw new InvalidOperationException("The Win32 target window or TabView hit point moved before pointer movement.");
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck exact TabView generated button before native click" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveTabActionAsync(id, mappedTarget, attempt, token).ConfigureAwait(false);
        if (!IsAdmitted(exact) || !SameActionGeometry(geometry, exact.TabAction!.Action!.Geometry) ||
            exact.TabAction.Action.Geometry!.HitX != mappedTarget.X || exact.TabAction.Action.Geometry.HitY != mappedTarget.Y ||
            !SameGeometry(candidate.Window!, exact.Window!))
            throw Refused(exact, "The exact TabView generated button changed before click insertion; no click was sent.");

        Update(attempt, step => step with { Phase = "native TabView generated button click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(null);
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            if (Win32TestDesktop.GetClickPoint(exact.Window!, processId, mappedTarget.X, mappedTarget.Y) != point)
                throw new InvalidOperationException("The native window moved before the TabView click.");
            Win32TestDesktop.Click(targetWindow, processId, point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    private async Task<TestingObservation> ObserveTabActionAsync(string id, TestingTabActionTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id, target.X, target.Y)
        {
            TabActionProtocol = TestingProtocol.TabViewActionProtocolName,
            TabActionTarget = target
        }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.TabActionProtocol != TestingProtocol.TabViewActionProtocolName)
            throw new NotSupportedException("The application host does not support typed TabView action protocol 'gubb-tab-actions-v1'.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException(observation.Detail ?? "The TabView runtime ID is ambiguous; no input was sent.");
        if (observation.Status == "unsupported")
            throw new NotSupportedException(observation.Detail ?? "Typed TabView actions are unsupported.");
        return observation;
    }

    private static bool IsAdmitted(TestingObservation observation) => observation is
        { Status: "ok", Window: { Host: "Win32", InputBlocked: false }, TabAction.Action: { Admitted: true, Geometry: not null } };

    private InvalidOperationException Refused(TestingObservation observation, string fallback)
    {
        string detail = observation.TabAction?.Action?.Detail ?? observation.Detail ?? fallback;
        return new InvalidOperationException($"{detail} No native click was inserted.");
    }

    private static bool SameActionGeometry(TestingTabActionGeometry first, TestingTabActionGeometry? second) =>
        second is not null && first.Left == second.Left && first.Top == second.Top &&
        first.Width == second.Width && first.Height == second.Height &&
        first.ClipLeft == second.ClipLeft && first.ClipTop == second.ClipTop &&
        first.ClipWidth == second.ClipWidth && first.ClipHeight == second.ClipHeight &&
        first.LayoutRevision == second.LayoutRevision;
}
