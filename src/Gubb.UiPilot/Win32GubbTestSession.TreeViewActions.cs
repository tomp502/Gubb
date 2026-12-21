using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    protected override async Task ClickTreeViewLeafCoreAsync(GubbTestTreeViewLeafLocator locator,
        ActionAttempt attempt, CancellationToken token)
    {
        if (WindowInfo is not { Host: "Win32" } info || _initialWindow is not { } initialWindow ||
            initialWindow.Id != info.Id || locator.Window.Id != info.Id || locator.Window.Handle != info.Handle)
            throw new InvalidOperationException("Exact TreeView row input requires the observed ordinary Win32 main window.");
        nint targetWindow = TargetWindow(null);
        if (targetWindow != (nint)initialWindow.Handle)
            throw new InvalidOperationException("The TreeView locator belongs to a replaced window; no input was sent.");

        TestingTreeViewActionGeometry firstGeometry = locator.Geometry;
        TestingTreeViewActionTarget target = new(locator.TreeIdentity, locator.TreeAttachment, locator.Revision,
            locator.Path, locator.CaptionIdentity, locator.CaptionAttachment, firstGeometry,
            firstGeometry.HitX, firstGeometry.HitY);
        TestingObservation candidate = await ObserveTreeViewActionAsync(locator.Id, target, attempt, token).ConfigureAwait(false);
        if (!IsTreeViewAdmitted(candidate) || candidate.TreeViewAction?.Geometry is not { } currentGeometry ||
            !SameTreeViewGeometry(firstGeometry, currentGeometry) || !SameGeometry(locator.Window, candidate.Window!))
            throw RefuseTreeView(candidate, "The exact TreeView leaf is stale, hidden, clipped or blocked; no input was sent.");

        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(locator.Window, processId,
            firstGeometry.HitX, firstGeometry.HitY);
        TestingTreeViewActionGeometry expectedGeometry = firstGeometry with
        { HitX = point.LogicalX, HitY = point.LogicalY };
        target = target with { ExpectedGeometry = expectedGeometry, X = point.LogicalX, Y = point.LogicalY };

        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "recheck exact TreeView leaf before pointer movement" });
        TestingObservation beforeMove = await ObserveTreeViewActionAsync(locator.Id, target, attempt, token).ConfigureAwait(false);
        if (!IsTreeViewAdmitted(beforeMove) || beforeMove.TreeViewAction?.Geometry is not { } beforeGeometry ||
            !SameTreeViewGeometry(expectedGeometry, beforeGeometry) || !SameGeometry(candidate.Window!, beforeMove.Window!))
            throw RefuseTreeView(beforeMove, "The exact TreeView leaf changed before pointer movement; no click was sent.");

        point = Win32TestDesktop.GetClickPoint(beforeMove.Window!, processId, point.LogicalX, point.LogicalY);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null) != targetWindow ||
                Win32TestDesktop.GetClickPoint(beforeMove.Window!, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The Win32 window or TreeView hit point changed before pointer movement.");
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck exact TreeView leaf before native click" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveTreeViewActionAsync(locator.Id, target with
        { X = point.LogicalX, Y = point.LogicalY, ExpectedGeometry = expectedGeometry with
            { HitX = point.LogicalX, HitY = point.LogicalY } }, attempt, token).ConfigureAwait(false);
        if (!IsTreeViewAdmitted(exact) || exact.TreeViewAction?.Geometry is not { } exactGeometry ||
            !SameTreeViewGeometry(expectedGeometry with { HitX = point.LogicalX, HitY = point.LogicalY }, exactGeometry) ||
            !SameGeometry(candidate.Window!, exact.Window!))
            throw RefuseTreeView(exact, "The exact TreeView leaf changed before click insertion; no click was sent.");

        Update(attempt, step => step with { Phase = "native click on exact TreeView file row" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null) != targetWindow)
                throw new InvalidOperationException("The main HWND changed before the TreeView click.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            if (Win32TestDesktop.GetClickPoint(exact.Window!, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The native window moved before the TreeView click.");
            Win32TestDesktop.Click(targetWindow, processId, point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    private async Task<TestingObservation> ObserveTreeViewActionAsync(string id, TestingTreeViewActionTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingRequest request = new(id)
        {
            TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName,
            TreeViewActionTarget = target
        };
        TestingObservation observation;
        while (true)
        {
            observation = await ObserveAsync(request, attempt, token, allowUnsupported: true,
                allowAmbiguous: true, recordText: false).ConfigureAwait(false);
            if (observation.Status != "not-ready")
                break;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        if (observation.TreeViewActionProtocol != TestingProtocol.TreeViewActionProtocolName)
            throw new NotSupportedException("The application host does not support exact TreeView row protocol 'gubb-tree-row-actions-v1'.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException(observation.Detail ?? "The TreeView runtime ID or row path is ambiguous; no input was sent.");
        if (observation.Status == "unsupported")
            throw new NotSupportedException(observation.Detail ?? "Exact TreeView row input is unsupported.");
        return observation;
    }

    private static bool IsTreeViewAdmitted(TestingObservation observation) => observation is
        { Status: "ok", Window: { Host: "Win32", InputBlocked: false }, TreeViewAction: { Admitted: true, Geometry: not null } };

    private InvalidOperationException RefuseTreeView(TestingObservation observation, string fallback)
    {
        string detail = observation.TreeViewAction?.Detail ?? observation.Detail ?? fallback;
        return new InvalidOperationException($"{detail} No native click was inserted.");
    }

    private static bool SameTreeViewGeometry(TestingTreeViewActionGeometry first,
        TestingTreeViewActionGeometry second) => first.Left == second.Left && first.Top == second.Top &&
        first.Width == second.Width && first.Height == second.Height && first.ClipLeft == second.ClipLeft &&
        first.ClipTop == second.ClipTop && first.ClipWidth == second.ClipWidth && first.ClipHeight == second.ClipHeight &&
        first.HitX == second.HitX && first.HitY == second.HitY && first.LayoutRevision == second.LayoutRevision;
}
