using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    private const string ToolTipTestProtocol = TestingProtocol.ToolTipProtocolName;
    private const string ToolTipTargetId = "change-inactive";

    protected override async Task<GubbTestToolTipProofTarget> RunToolTipProofCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        await EnsureForegroundAsync(TargetWindow(null), processId, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with { Phase = "discover exact registered tool-tip target and committed hit" });
        TestingObservation discovery = await ObserveToolTipAsync(ToolTipTargetId, null, null, null,
            attempt, token).ConfigureAwait(false);
        if (discovery.Window is not { Host: "Win32" } window || discovery.Element is not
            { Id: ToolTipTargetId, Enabled: true, Visible: true, HitX: { } hitX, HitY: { } hitY } element ||
            !double.IsFinite(hitX) || !double.IsFinite(hitY))
            throw new InvalidOperationException("The exact visible Quote tooltip target did not provide a committed Win32 hit point.");
        TestingToolTipState initial = RequireToolTipState(discovery, "discover", admitted: true);
        if (initial.ElementIdentity <= 0 || initial.Attachment <= 0 || initial.GeometryRevision <= 0)
            throw new InvalidDataException("The tool-tip discovery did not return a positive identity, attachment and committed geometry revision.");
        var pin = new TestingToolTipTarget(initial.ElementIdentity, initial.Attachment, initial.GeometryRevision);
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(window, processId, hitX, hitY);
        Win32TestDesktop.PointerEvidence pointer = Win32TestDesktop.ReadPointerEvidence(
            checked((nint)window.Handle), processId, window);
        if (pointer.Screen == point.Screen)
        {
            if (element.Left is not double left || element.Top is not double top ||
                element.Width is not double width || width <= 0 || element.Height is not double height || height <= 0)
                throw new InvalidOperationException("The default tooltip point already matches the cursor and no bounded alternate target point is available.");
            double alternateX = left + width * 0.25;
            double alternateY = top + height * 0.5;
            Win32TestDesktop.ClickPoint alternate = Win32TestDesktop.GetClickPoint(window, processId,
                alternateX, alternateY);
            if (alternate.Screen == point.Screen)
                throw new InvalidOperationException("The one bounded alternate tooltip hit rounds to the current cursor point; no pointer move was attempted.");
            point = alternate;
        }

        Update(attempt, step => step with
        {
            Phase = "re-observe exact target, attachment, geometry, DPI and rounded hit before pointer movement",
            ElementIdentity = pin.ElementIdentity,
            ElementAttachment = pin.Attachment,
            ElementRevision = pin.GeometryRevision,
            ElementWindowId = window.Id,
            LogicalHitX = point.LogicalX,
            LogicalHitY = point.LogicalY,
            ExpectedWindowHandle = window.Handle,
            ExpectedProcessId = processId
        });
        TestingObservation exact = await ObserveToolTipAsync(ToolTipTargetId, point.LogicalX, point.LogicalY,
            pin, attempt, token).ConfigureAwait(false);
        TestingToolTipState exactState = RequireToolTipState(exact, "re-observe", admitted: true);
        if (!SamePin(initial, exactState) || exact.Window is not { Host: "Win32" } exactWindow ||
            exactWindow.Id != window.Id || exactWindow.Handle != window.Handle || exactWindow.Renderer != window.Renderer ||
            exactWindow.Frame != window.Frame || !SameGeometry(window, exactWindow) ||
            exact.Element is not { Id: ToolTipTargetId } exactElement ||
            exactElement.Left != element.Left || exactElement.Top != element.Top ||
            exactElement.Width != element.Width || exactElement.Height != element.Height ||
            exactElement.HitX is not double exactHitX || exactElement.HitY is not double exactHitY ||
            Win32TestDesktop.GetClickPoint(exactWindow, processId, exactHitX, exactHitY) != point)
            throw new InvalidOperationException("The exact tool-tip target, committed geometry, DPI or rounded native hit changed before pointer movement.");

        Update(attempt, step => step with { Phase = "verify native move route before SetCursorPos" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            nint targetWindow = TargetWindow(null);
            if (targetWindow != checked((nint)window.Handle) ||
                Win32TestDesktop.GetClickPoint(exactWindow, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The main HWND or native client hit changed before tool-tip pointer movement.");
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen, beforeMove: () =>
                Update(attempt, step => step with
                {
                    Phase = "SetCursorPos to exact admitted tool-tip target",
                    Status = "native-move-attempting"
                }));
        }
        Update(attempt, step => step with { Status = "native-move-succeeded" });

        TestingToolTipAppearance baseline = await WaitForToolTipAppearanceAsync(point, pin,
            "#181818", "#FFF8DC", expectedGeneration: null, attempt, token).ConfigureAwait(false);
        TestingToolTipAppearance themeStyle = await WaitForToolTipAppearanceAsync(point, pin,
            "#FFFFFF", "#0057FF", baseline.Generation, attempt, token).ConfigureAwait(false);
        TestingToolTipAppearance authorStyle = await WaitForToolTipAppearanceAsync(point, pin,
            "#FF00FF", "#FFFF00", baseline.Generation, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with
        {
            Phase = "complete",
            Status = "style-refreshed",
            ObservedText = CleanNullable($"pointerMove=native-move-succeeded; generation={baseline.Generation}; " +
                $"baseline={baseline.Foreground}/{baseline.Background}; " +
                $"theme={themeStyle.Foreground}/{themeStyle.Background}; author={authorStyle.Foreground}/{authorStyle.Background}")
        });
        return new GubbTestToolTipProofTarget(pin, point.LogicalX, point.LogicalY, window);
    }

    protected override async Task WaitForToolTipTargetRemovalCoreAsync(GubbTestToolTipProofTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "wait for exact target removal and overlay dismissal" });
        while (true)
        {
            TestingObservation removed = await ObserveAsync(new TestingRequest(ToolTipTargetId)
            {
                ToolTipProtocol = ToolTipTestProtocol
            }, attempt, token, recordText: false, allowStale: true).ConfigureAwait(false);
            if (removed.ToolTipProtocol != ToolTipTestProtocol)
                throw new NotSupportedException("The application host lost the tool-tip protocol during target removal.");
            if (removed.Status == "missing")
            {
                if (removed.ToolTip is not null)
                    throw new InvalidDataException("A missing tooltip target still exposed tooltip state.");
                break;
            }
            if (removed.Status == "ok")
            {
                if (removed.ToolTip is not { } state || !SamePin(target.Pin, state) ||
                    removed.Window is not { Host: "Win32" } window || window.Id != target.Window.Id ||
                    window.Handle != target.Window.Handle || window.Renderer != target.Window.Renderer ||
                    window.Frame != target.Window.Frame || !SameGeometry(target.Window, window))
                    throw new InvalidOperationException("The tooltip removal wait changed the exact owner window, target identity, attachment or geometry.");
            }
            else if (removed.Status is not "not-ready")
                throw new InvalidOperationException($"The opted-in tool-tip target removal returned '{removed.Status}'. {CleanNullable(removed.Detail)}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { Phase = "complete", Status = "missing", ObservedText = "tool-tip=null" });
    }

    protected override async Task RefuseStaleToolTipTargetCoreAsync(GubbTestToolTipProofTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "verify pinned admission refuses after detach" });
        TestingObservation stale = await ObserveToolTipAsync(ToolTipTargetId, target.LogicalX, target.LogicalY,
            target.Pin, attempt, token, allowStale: true).ConfigureAwait(false);
        if (stale.Status != "stale" || stale.ToolTipProtocol != ToolTipTestProtocol || stale.ToolTip is not null)
            throw new InvalidDataException("The pinned tool-tip action did not produce a typed stale refusal after target removal.");
        if (attempt.Step.AttemptedInputEvents != 0 || attempt.Step.InsertedInputEvents != 0)
            throw new InvalidDataException("The stale pinned tool-tip action recorded native input.");
        Update(attempt, step => step with
        {
            Phase = "complete",
            Status = "stale",
            ObservedText = "pinned=stale; attempted=0; inserted=0"
        });
    }

    private async Task<TestingToolTipAppearance> WaitForToolTipAppearanceAsync(
        Win32TestDesktop.ClickPoint point, TestingToolTipTarget pin, string foreground, string background,
        long? expectedGeneration, ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = $"wait for tool-tip appearance {foreground}/{background}" });
        while (true)
        {
            TestingObservation observation = await ObserveToolTipAsync(ToolTipTargetId, point.LogicalX,
                point.LogicalY, pin, attempt, token).ConfigureAwait(false);
            TestingToolTipState state = RequireToolTipState(observation, "wait", admitted: true);
            if (!SamePin(pin, state))
                throw new InvalidOperationException("The tool-tip target identity or geometry changed while its style refreshed.");
            TestingToolTipAppearance? observedAppearance = state.Appearance;
            string diagnostic = BoundToolTipDiagnostic(state.Diagnostic);
            Update(attempt, step => step with
            {
                ObservedText = observedAppearance is null
                    ? $"pin=admitted; appearance=absent; generation=absent; palette=absent; diagnostic={diagnostic}"
                    : $"pin=admitted; appearance=present; generation={observedAppearance.Generation}; " +
                      $"foreground={BoundPaletteValue(observedAppearance.Foreground)}; " +
                      $"background={BoundPaletteValue(observedAppearance.Background)}; diagnostic={diagnostic}"
            });
            if (state.Appearance is { } appearance &&
                string.Equals(appearance.Foreground, foreground, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(appearance.Background, background, StringComparison.OrdinalIgnoreCase))
            {
                if (appearance.Generation <= 0 || expectedGeneration is long generation && appearance.Generation != generation)
                    throw new InvalidDataException("The tool-tip overlay generation changed during an in-place style refresh.");
                return appearance;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static string BoundPaletteValue(string value) => value.Length <= 64 ? value : value[..61] + "...";
    private static string BoundToolTipDiagnostic(string? value) => string.IsNullOrEmpty(value)
        ? "no-stage-observed"
        : value.Length <= 96 ? value : value[..93] + "...";

    private async Task<TestingObservation> ObserveToolTipAsync(string id, double? x, double? y,
        TestingToolTipTarget? pin, ActionAttempt attempt, CancellationToken token, bool allowStale = false)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id, x, y)
        {
            ToolTipProtocol = ToolTipTestProtocol,
            ToolTipTarget = pin
        }, attempt, token, recordText: false, allowStale: allowStale, allowBlocked: true).ConfigureAwait(false);
        if (observation.ToolTipProtocol != ToolTipTestProtocol)
            throw new NotSupportedException("The application host does not support tool-tip proof protocol 'gubb-tooltip-proof-v1'.");
        return observation;
    }

    private static TestingToolTipState RequireToolTipState(TestingObservation observation, string phase,
        bool admitted)
    {
        if (observation.Status != "ok" || observation.ToolTip is not { } state || state.Admitted != admitted)
            throw new InvalidOperationException($"Tool-tip {phase} returned '{observation.Status}' without the required admission. {observation.Detail}");
        return state;
    }

    private static bool SamePin(TestingToolTipState expected, TestingToolTipState actual) =>
        expected.ElementIdentity == actual.ElementIdentity && expected.Attachment == actual.Attachment &&
        expected.GeometryRevision == actual.GeometryRevision;

    private static bool SamePin(TestingToolTipTarget expected, TestingToolTipState actual) =>
        expected.ElementIdentity == actual.ElementIdentity && expected.Attachment == actual.Attachment &&
        expected.GeometryRevision == actual.GeometryRevision;

}
