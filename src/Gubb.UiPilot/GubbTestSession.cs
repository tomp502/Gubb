using System.Runtime.ExceptionServices;
using Gubb.Controls;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed record GubbTestTreeViewLeafLocator(string Id, string SessionIdentity, string WindowId,
    IReadOnlyList<string> Path,
    long TreeIdentity, long TreeAttachment, long Revision, long CaptionIdentity, long CaptionAttachment,
    TestingTreeViewActionGeometry Geometry, TestingWindow Window);

internal abstract partial class GubbTestSession(TimeSpan actionTimeout, CancellationToken lifetime, Func<string, string> clean)
{
    protected sealed record ControlDrag(GubbTestExactTarget Target, (double X, double Y) Start,
        (double X, double Y)[] Moves, int? InterruptAfter,
        Func<int, GubbTestControlDetails, bool> Reached);

    protected enum DragScrollPosition { OutsideAboveViewport, Restored }
    protected static void RequireSliderThumbAdmission(TestingSliderActionAdmission admission)
    {
        if (!HasValidSliderThumbAdmission(admission))
            throw new InvalidOperationException("A matching Gubb host is required for Slider thumb drags; the host did not report valid thumb width and grab offset facts.");
    }

    internal static bool HasValidSliderThumbAdmission(TestingSliderActionAdmission admission) =>
        admission.ThumbWidth is { } width && double.IsFinite(width) && width > 0 &&
        admission.GrabOffset is { } offset && double.IsFinite(offset) && offset >= 0 && offset <= width;

    protected static readonly TimeSpan ObservationInterval = TimeSpan.FromMilliseconds(30);
    internal const int MaximumTypedCharacters = 2048;
    private const int MaximumRetiredDialogTokens = 16;
    private const int MaximumWindowGeometryDetailLength = 512;
    protected const double ListViewStartWidth = 270;
    protected const double ListViewNeighbourWidth = 220;
    protected const double MaximumListViewWidth = 330;
    protected const string ListViewFirstColumnCaption = "Name";

    protected readonly object InputGate = new();
    private readonly string _dataGridSessionIdentity = Guid.NewGuid().ToString("N");
    private readonly List<ActionAttempt> _steps = [];
    private Task? _active;
    private ExceptionDispatchInfo? _actionFailure;
    private bool _stopped;
    private bool _inputStarted;
    private bool _activationAttempted;
    internal bool UserCloseAttempted { get; private set; }
    internal bool UserCloseRequested { get; private set; }
    private ClientDialogBinding? _dialogBinding;
    private readonly Queue<string> _retiredDialogTokenOrder = [];

    private sealed record ClientDialogBinding(string Token, GubbTestDialogRole Role, string Title, string WindowId, nint Handle);

    internal GubbTestWindowInfo? WindowInfo { get; private set; }
    internal virtual bool PipeSynchronized => true;
    internal virtual GubbTestX11WindowInfo? X11WindowInfo => null;
    internal virtual Task RequestCleanupCloseAsync(CancellationToken token) =>
        Task.FromException(new NotSupportedException("Linux cleanup close is not implemented by this test driver."));

    internal Task<GubbTestElementObservation> ObserveElementForCaseAsync(string id, CancellationToken token,
        TestingOwnedWindowScope? scope = null) =>
        StartValueActionAsync(new GubbTestStep("read case element state", clean(id)), async (attempt, deadline) =>
        {
            while (true)
            {
                Update(attempt, step => step with { Phase = "observe case element state" });
                TestingObservation observation = await ObserveAsync(new TestingRequest(id), attempt, deadline, recordText: false)
                    .ConfigureAwait(false);
                if (observation.Status == "not-ready")
                {
                    if (observation.Element is not null)
                        throw new InvalidDataException("The host returned element facts with a not-ready case-element status.");
                    Update(attempt, step => step with { Phase = "wait for case element state" });
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status != "ok" || observation.Element is not { } element || element.Id != id)
                    throw new InvalidOperationException($"Element '{clean(id)}' observation returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
                return new GubbTestElementObservation(element.Kind, element.Enabled, element.Visible,
                    element.Left, element.Top, element.Width, element.Height, element.Text);
            }
        }, token, ownedWindowScope: scope);

    internal Task DragToScrollEdgeAndBackAsync(string sourceId, string viewportId, string destinationId,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportId);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationId);
        return StartActionAsync(new GubbTestStep("drag through opted-in ScrollPanel edges", clean(sourceId)),
            (attempt, deadline) => DragToScrollEdgeAndBackCoreAsync(sourceId, viewportId, destinationId,
                attempt, deadline), token);
    }

    protected virtual Task DragToScrollEdgeAndBackCoreAsync(string sourceId, string viewportId,
        string destinationId, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Held element drags are available only on Win32 and native Wayland.");

    protected virtual Task DragControlCoreAsync(ControlDrag drag, ActionAttempt attempt,
        CancellationToken token) =>
        throw new NotSupportedException("Exact custom-control drags are available only on Win32 and native Wayland.");

    protected async Task WaitForDragObservationAsync(ControlDrag drag, int index,
        bool captured, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            Update(attempt, step => step with { Phase = $"observe custom-control drag position {index}" });
            (TestingObservation observation, GubbTestControlDetails details) =
                await ReadControlDetailsWithinActionAsync(drag.Target.Id, drag.Target, attempt, token).ConfigureAwait(false);
            if (observation.Window is not { KeyboardFocused: true } window || window.InputBlocked != captured)
                throw new InvalidOperationException("The custom-control drag lost its focused window or expected native input capture.");
            if (drag.Reached(index, details))
                return;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected async Task<GubbTestControlState> WaitForDragDestinationPositionAsync(string id,
        GubbTestControlState original, GubbTestControlState viewport, DragScrollPosition position,
        ActionAttempt attempt, CancellationToken token)
    {
        if (original.Bounds is not { } originalBounds || viewport.ClipBounds is not { } viewportClip)
            throw new InvalidOperationException("The original destination and viewport require committed geometry.");

        GubbTestControlState? lastState = null;
        try
        {
            while (true)
            {
                GubbTestControlState current = await ReadControlStateWithinActionAsync(id, attempt, token)
                    .ConfigureAwait(false);
                lastState = current;
                if (current.Status == GubbTestControlStateStatus.NotReady)
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }

                RequireSameDragElement(original, current, id);
                if (current.Bounds is not { } currentBounds || Math.Abs(currentBounds.Left - originalBounds.Left) > 1)
                    throw new InvalidOperationException($"The held drag changed the horizontal position of destination '{id}'.");

                bool targetIsOutsideAbove = currentBounds.Top + currentBounds.Height <= viewportClip.Top &&
                    currentBounds.Top < originalBounds.Top - 8;
                if (position == DragScrollPosition.OutsideAboveViewport && targetIsOutsideAbove)
                    return current;
                if (position == DragScrollPosition.Restored && current.ClipBounds is { Width: > 0, Height: > 0 } &&
                    Math.Abs(currentBounds.Top - originalBounds.Top) <= 2)
                    return current;

                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            string lastBounds = lastState?.Bounds?.ToString() ?? "unavailable";
            string lastClip = lastState?.ClipBounds?.ToString() ?? "unavailable";
            throw new OperationCanceledException(
                $"The held drag did not reach {position}; last destination bounds={lastBounds}, clip={lastClip}.",
                error, token);
        }
    }

    protected static void RequireDragElement(GubbTestControlState state, string id)
    {
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind is null || state.Identity is null ||
            state.Attachment is null || state.WindowId is null || state.Enabled != true || state.Visible != true ||
            state.Bounds is not { Width: > 0, Height: > 0 })
            throw new InvalidOperationException($"The exact drag element '{id}' is not an attached enabled control with committed bounds.");
    }

    private static void RequireSameDragElement(GubbTestControlState expected, GubbTestControlState current, string id)
    {
        if (current.Status != GubbTestControlStateStatus.Present || current.Identity != expected.Identity ||
            current.Attachment != expected.Attachment || current.WindowId != expected.WindowId ||
            current.Enabled != true || current.Visible != true)
            throw new InvalidOperationException($"The exact drag element '{id}' was replaced or retired during edge scrolling.");
    }

    protected static (double X, double Y) Centre(GubbTestBounds bounds) =>
        (bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    protected async Task RequireDragPointInsideViewportAsync(string viewportId, GubbTestControlState expected,
        double x, double y, ActionAttempt attempt, CancellationToken token)
    {
        GubbTestControlState current = await ReadControlStateWithinActionAsync(viewportId, attempt, token)
            .ConfigureAwait(false);
        if (current.Status != GubbTestControlStateStatus.Present || current.Identity != expected.Identity ||
            current.Attachment != expected.Attachment || current.WindowId != expected.WindowId ||
            current.Visible != true || current.ClipBounds is not { Width: > 20, Height: > 60 } clip ||
            x < clip.Left || x >= clip.Left + clip.Width || y < clip.Top || y >= clip.Top + clip.Height)
            throw new InvalidOperationException("The held drag edge is no longer inside the exact visible ScrollPanel viewport.");
    }

    protected async Task RequireDragPointInsideDestinationAsync(string destinationId,
        GubbTestControlState expected, double x, double y, ActionAttempt attempt, CancellationToken token)
    {
        GubbTestControlState current = await ReadControlStateWithinActionAsync(destinationId, attempt, token)
            .ConfigureAwait(false);
        if (current.Status != GubbTestControlStateStatus.Present || current.Identity != expected.Identity ||
            current.Attachment != expected.Attachment || current.WindowId != expected.WindowId ||
            current.Visible != true || current.ClipBounds is not { Width: > 0, Height: > 0 } clip ||
            x < clip.Left || x >= clip.Left + clip.Width || y < clip.Top || y >= clip.Top + clip.Height)
            throw new InvalidOperationException("The exact restored drop destination no longer contains the captured pointer.");
    }

    internal Task<GubbTestWindow> OpenOwnedWindowAsync(string openerId, string childRootId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(openerId);
        ArgumentException.ThrowIfNullOrEmpty(childRootId);
        return StartValueActionAsync(new GubbTestStep("open and select owned window", clean(childRootId)), async (attempt, deadline) =>
        {
            await ClickAsync(openerId, null, null, null, attempt, deadline).ConfigureAwait(false);
            if (attempt.OwnedWindowHandoffScope is { } handoffScope)
                return new GubbTestWindow(this, ownedWindowScope: handoffScope);

            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest
                {
                    OwnedWindow = new TestingOwnedWindowRequest("select", childRootId)
                }, attempt, deadline, recordText: false).ConfigureAwait(false);
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status != "ok" || observation.OwnedWindow is not { } scope ||
                    observation.Window is null)
                    throw new InvalidOperationException($"Owned window '{clean(childRootId)}' selection returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
                return new GubbTestWindow(this, ownedWindowScope: scope);
            }
        }, token, ownedWindowHandoffRootId: childRootId);
    }

    internal Task<GubbTestWindowPlacement> ReadWindowPlacementAsync(TestingOwnedWindowScope? scope,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read exact Win32 window placement", null),
            (attempt, deadline) => ReadWindowPlacementCoreAsync(attempt, deadline), token,
            ownedWindowScope: scope);

    internal Task MoveOwnedWindowAsync(TestingOwnedWindowScope scope, int targetLeft, int targetTop,
        CancellationToken token) =>
        StartActionAsync(new GubbTestStep("move exact owned Gubb-drawn window by its caption", null),
            (attempt, deadline) => MoveOwnedWindowCoreAsync(targetLeft, targetTop, attempt, deadline), token,
            ownedWindowScope: scope);

    protected virtual Task<GubbTestWindowPlacement> ReadWindowPlacementCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Native window placement is available only on Win32.");

    protected virtual Task MoveOwnedWindowCoreAsync(int targetLeft, int targetTop,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Owned-window caption movement is available only on Win32.");

    internal Task ClickOwnedAsync(TestingOwnedWindowScope scope, string id, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("click owned-window element", clean(id)),
            (attempt, deadline) => ClickAsync(id, null, null, null, attempt, deadline),
            token, ownedWindowScope: scope);

    internal Task<GubbTestStep> ObserveOwnedClickAdmissionAsync(TestingOwnedWindowScope scope, string id,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("observe owned-window click admission", clean(id)),
            async (attempt, deadline) =>
            {
                while (true)
                {
                    TestingObservation observation = await ObserveAsync(new TestingRequest(id), attempt, deadline,
                        recordText: false, allowStale: true).ConfigureAwait(false);
                    if (observation.Status == "not-ready")
                    {
                        Update(attempt, step => step with { Phase = "wait for owned-window click admission" });
                        await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                        continue;
                    }
                    return attempt.Step;
                }
            }, token, ownedWindowScope: scope);

    internal Task ClickOwnedOwnerAsync(TestingOwnedWindowScope scope, string id, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("click owner element from owned window", clean(id)),
            (attempt, deadline) => ClickAsync(id, null, null, null, attempt, deadline),
            token, ownedWindowScope: scope, ownedWindowOwnerTarget: true);

    internal Task<GubbTestControlState> ReadOwnedControlStateAsync(TestingOwnedWindowScope scope, string id,
        CancellationToken token) => ReadControlStateAsync(id, null, null, token, ownedWindowScope: scope);

    internal Task<GubbTestTextState> ReadOwnedTextStateAsync(TestingOwnedWindowScope scope, string id,
        CancellationToken token) => ReadTextStateAsync(id, null, null, null, null, token, exactTarget: null,
            ownedWindowScope: scope);

    internal Task CloseOwnedWindowAsync(TestingOwnedWindowScope scope, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("close owned window", clean(scope.RootId)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "request close for pinned owned window" });
            await RequestOwnedWindowCloseCoreAsync(scope, attempt, deadline).ConfigureAwait(false);
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest(), attempt, deadline,
                    recordText: false, allowStale: true, allowBlocked: true, allowClosed: true).ConfigureAwait(false);
                if (observation.Status == "stale")
                {
                    await OnOwnedWindowRetiredAsync(scope, attempt, deadline).ConfigureAwait(false);
                    return;
                }
                if (observation.Status is "blocked" or "closed")
                    throw new InvalidOperationException($"Owned-window retirement returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
                if (observation.Status != "ok")
                    throw new InvalidOperationException($"Owned-window retirement returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
        }, token, ownedWindowScope: scope);

    internal Task<GubbTestWindowGeometry> ReadWindowGeometryAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read main window geometry", null), async (attempt, deadline) =>
        {
            TestingWindow window = await ObserveCompletedMainWindowAsync(attempt, deadline, token).ConfigureAwait(false);
            return await ReadWindowGeometryCoreAsync(window, attempt, deadline).ConfigureAwait(false);
        }, token);

    internal async Task BeginPerformanceCaptureAsync(CancellationToken token)
    {
        await StartValueActionAsync(new GubbTestStep("begin renderer frame capture", null), async (attempt, deadline) =>
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                PerformanceCaptureOperation = TestingProtocol.PerformanceCaptureBeginOperation
            }, attempt, deadline, recordText: false).ConfigureAwait(false);
            if (observation.PerformanceCapture is null)
                throw new InvalidDataException("The host omitted the renderer frame capture result.");
            return true;
        }, token).ConfigureAwait(false);
    }

    internal Task<System.Text.Json.JsonElement> EndPerformanceCaptureAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("end renderer frame capture", null), async (attempt, deadline) =>
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                PerformanceCaptureOperation = TestingProtocol.PerformanceCaptureEndOperation
            }, attempt, deadline, recordText: false).ConfigureAwait(false);
            return observation.PerformanceCapture ??
                throw new InvalidDataException("The host omitted the renderer frame capture result.");
        }, token);

    internal Task<GubbTestScreenshot> CaptureScreenshotAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("capture main window screenshot", null), async (attempt, deadline) =>
        {
            TestingWindow before = await ObserveCompletedMainWindowAsync(attempt, deadline, token).ConfigureAwait(false);
            GubbTestWindowGeometry beforeGeometry = await ReadWindowGeometryCoreAsync(before, attempt, deadline).ConfigureAwait(false);
            deadline.ThrowIfCancellationRequested();
            GubbTestScreenshot screenshot = await CaptureScreenshotCoreAsync(beforeGeometry, attempt, deadline).ConfigureAwait(false);
            deadline.ThrowIfCancellationRequested();

            TestingWindow after = await ObserveCompletedMainWindowAsync(attempt, deadline, token).ConfigureAwait(false);
            GubbTestWindowGeometry afterGeometry = await ReadWindowGeometryCoreAsync(after, attempt, deadline).ConfigureAwait(false);
            if (beforeGeometry with { Revision = afterGeometry.Revision } != afterGeometry)
                throw new InvalidOperationException("The committed main-window geometry changed during screenshot capture.");
            return screenshot;
        }, token);

    internal Task ActivateMainWindowForScreenshotAsync(CancellationToken token) =>
        StartActionAsync(new GubbTestStep("request foreground and wait for main window before screenshot", null), async (attempt, deadline) =>
        {
            TestingWindow window = await ObserveCompletedMainWindowAsync(attempt, deadline, token).ConfigureAwait(false);
            await ActivateMainWindowForScreenshotCoreAsync(window, attempt, deadline).ConfigureAwait(false);
        }, token);

    protected virtual Task ActivateMainWindowForScreenshotCoreAsync(TestingWindow window,
        ActionAttempt attempt, CancellationToken token) =>
        throw new PlatformNotSupportedException("Foreground activation for screenshots is available only on Win32.");

    protected async Task<TestingWindow> ObserveCompletedMainWindowAsync(ActionAttempt attempt,
        CancellationToken deadline, CancellationToken callerToken)
    {
        string lastStatus = "unavailable";
        string? lastDetail = null;
        TestingObservation observation;
        while (true)
        {
            Update(attempt, step => step with { Phase = "observe completed main window geometry" });
            try
            {
                observation = await ObserveAsync(new TestingRequest(), attempt, deadline,
                    recordText: false, maximumErrorDetailLength: MaximumWindowGeometryDetailLength).ConfigureAwait(false);
            }
            catch (OperationCanceledException error) when (deadline.IsCancellationRequested &&
                !callerToken.IsCancellationRequested && !lifetime.IsCancellationRequested)
            {
                throw WindowGeometryTimeout(lastStatus, lastDetail, error);
            }

            lastStatus = observation.Status;
            lastDetail = BoundWindowGeometryDetail(observation.Detail);
            Update(attempt, step => step with
            {
                ObservedText = lastDetail is null ? null : $"Host detail: {lastDetail}"
            });
            if (observation.Status != "not-ready") break;

            Update(attempt, step => step with { Phase = "wait for completed main window geometry" });
            try
            {
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
            catch (OperationCanceledException error) when (deadline.IsCancellationRequested &&
                !callerToken.IsCancellationRequested && !lifetime.IsCancellationRequested)
            {
                throw WindowGeometryTimeout(lastStatus, lastDetail, error);
            }
        }

        if (observation.Status != "ok")
        {
            throw new InvalidOperationException(
                $"The main window geometry observation returned '{clean(observation.Status)}'. " +
                (string.IsNullOrWhiteSpace(lastDetail) ? "The host did not report completed geometry." : lastDetail));
        }
        if (observation.Window is not { } window)
            throw new InvalidOperationException("The main window geometry was not available from the opted-in host.");
        return window;
    }

    private static TimeoutException WindowGeometryTimeout(string lastStatus, string? lastDetail,
        OperationCanceledException error)
    {
        string detail = lastDetail is null ? string.Empty : $" Host detail: {lastDetail}";
        return new TimeoutException($"Action 'read main window geometry' timed out while waiting for completed geometry (last status {lastStatus}).{detail}", error);
    }

    private string? BoundWindowGeometryDetail(string? detail)
    {
        string? cleaned = CleanNullable(detail);
        return cleaned is { Length: > MaximumWindowGeometryDetailLength }
            ? cleaned[..MaximumWindowGeometryDetailLength]
            : cleaned;
    }

    internal Task<GubbTestCaptionButtonReceipt> ReadCaptionButtonHitAsync(GubbTestCaptionButton button,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("verify exact Gubb-drawn caption button hit", button.ToString()),
            (attempt, deadline) => ReadCaptionButtonHitCoreAsync(button, attempt, deadline), token);

    internal Task<GubbTestCaptionBoundaryReceipt> ReadGroupedCaptionBoundaryHitsAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("verify exact grouped Gubb-drawn caption boundaries", "Win32"),
            (attempt, deadline) => ReadGroupedCaptionBoundaryHitsCoreAsync(attempt, deadline), token);

    internal Task<GubbTestCaptionMinimiseReceipt> MinimiseCaptionAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("physically activate exact Gubb-drawn Minimise button", "Minimise"),
            (attempt, deadline) => MinimiseCaptionCoreAsync(attempt, deadline), token);

    internal Task<GubbTestCaptionMoveReceipt> MoveGroupedCaptionWindowAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("move exact Gubb-drawn window from grouped safe title", "HTCAPTION"),
            (attempt, deadline) => MoveGroupedCaptionWindowCoreAsync(attempt, deadline), token);

    internal async Task RunToolTipProofAsync(CancellationToken token)
    {
        GubbTestToolTipProofTarget target = await StartValueActionAsync(
            new GubbTestStep("verify exact registered tool-tip and compiled style refresh", "change-inactive"),
            (attempt, deadline) => RunToolTipProofCoreAsync(attempt, deadline), token).ConfigureAwait(false);
        await StartActionAsync(new GubbTestStep("wait for exact tool-tip target removal", "change-inactive"),
            (attempt, deadline) => WaitForToolTipTargetRemovalCoreAsync(target, attempt, deadline), token).ConfigureAwait(false);
        await StartActionAsync(new GubbTestStep("repeat pinned tool-tip action after removal", "change-inactive"),
            (attempt, deadline) => RefuseStaleToolTipTargetCoreAsync(target, attempt, deadline), token).ConfigureAwait(false);
    }

    internal Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("toggle exact Gubb-drawn Maximise/Restore button", "Maximise"),
            (attempt, deadline) => ToggleCaptionMaximiseCoreAsync(attempt, deadline), token);

    internal Task<GubbTestCaptionThemeSwitchProofReceipt> RunCaptionThemeSwitchProofAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("switch caption theme during exact captured Maximise press", "XP Blue to Windows 7"),
            (attempt, deadline) => RunCaptionThemeSwitchProofCoreAsync(attempt, deadline), token);

    internal Task<GubbTestWaylandCaptionThemeSwitchProofReceipt> RunWaylandCaptionThemeSwitchProofAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("switch Wayland caption theme during Maximise press", "XP Blue to Windows 7"),
            (attempt, deadline) => RunWaylandCaptionThemeSwitchProofCoreAsync(attempt, deadline), token);

    internal Task<GubbTestCaptionButtonActionReceipt> CancelCaptionButtonDragAsync(
        GubbTestCaptionButton button, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("drag exact Gubb-drawn caption button off and release", button.ToString()),
            (attempt, deadline) => CancelCaptionButtonDragCoreAsync(button, attempt, deadline), token);

    internal Task ActivateCaptionCloseAsync(CancellationToken token) =>
        StartActionAsync(new GubbTestStep("physically activate Gubb-drawn Close button", "Close"), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "verify exact main window before physical close" });
            UserCloseAttempted = true;
            await ActivateCaptionCloseCoreAsync(attempt, deadline).ConfigureAwait(false);
            UserCloseRequested = true;
            Update(attempt, step => step with { Phase = "complete", Status = "physical-user-close-requested" });
        }, token);

    internal Task ActivateDialogCaptionCloseAsync(string dialogToken, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dialogToken);
        if (!SupportsOwnedDialogs)
            throw new NotSupportedException("Owned message-box caption input is currently supported only on Win32.");
        return StartActionAsync(new GubbTestStep("physically activate owned MessageBox caption Close", "Close"),
            async (attempt, deadline) =>
            {
                if (IsExactRetiredDialogToken(dialogToken) ||
                    !MatchesDialogRole(dialogToken, GubbTestDialogRole.MessageBox.ToString()))
                {
                    const string detail = "The scoped MessageBox token is stale, replaced or belongs to another dialog.";
                    Update(attempt, step => step with { Phase = "reject stale owned MessageBox before native input",
                        Status = "stale", Error = detail });
                    throw new InvalidOperationException(detail);
                }
                Update(attempt, step => step with { Phase = "verify exact owned MessageBox before caption Close" });
                await ActivateOwnedMessageBoxCaptionCloseCoreAsync(dialogToken, attempt, deadline).ConfigureAwait(false);
                Update(attempt, step => step with { Phase = "complete", Status = "owned-message-box-caption-close-verified" });
            }, token);
    }

    internal Task<GubbTestWindowGeometry> ResizeRightEdgeAsync(double targetContentWidth, CancellationToken token)
    {
        if (!double.IsFinite(targetContentWidth) || targetContentWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth));
        return StartValueActionAsync(new GubbTestStep("resize main window from right edge", null),
            (attempt, deadline) => ResizeRightEdgeCoreAsync(targetContentWidth, attempt, deadline), token);
    }

    internal Task<GubbTestWindowGeometry> ResizeRightEdgeAsync(double targetContentWidth,
        GubbTestOutlineResizeOutcome outcome, CancellationToken token)
    {
        if (!double.IsFinite(targetContentWidth) || targetContentWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth));
        if (!Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(outcome));
        return StartValueActionAsync(new GubbTestStep("resize main window outline", outcome.ToString()),
            (attempt, deadline) => ResizeRightEdgeCoreAsync(targetContentWidth, outcome, attempt, deadline), token);
    }

    internal Task RequestMainWindowCloseAsync(CancellationToken token) =>
        StartActionAsync(new GubbTestStep("user close main window", null), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "verify exact main window before normal close" });
            UserCloseAttempted = true;
            await RequestMainWindowCloseCoreAsync(attempt, deadline).ConfigureAwait(false);
            UserCloseRequested = true;
            Update(attempt, step => step with { Phase = "complete", Status = "user-close-requested" });
        }, token);

    internal Task RequestMainWindowCloseForPromptAsync(CancellationToken token) =>
        StartActionAsync(new GubbTestStep("request main window close prompt", null), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "verify exact main window before close request" });
            await RequestMainWindowCloseCoreAsync(attempt, deadline).ConfigureAwait(false);
            Update(attempt, step => step with { Phase = "complete", Status = "close-prompt-requested" });
        }, token);

    internal abstract Task WaitForReadyAsync(CancellationToken token);

    internal Task<GubbTestDialog> WaitForDialogAsync(GubbTestDialogRole role, string exactTitle, CancellationToken token)
    {
        ValidateDialogRequest(role, exactTitle);

        return StartValueActionAsync(new GubbTestStep("wait for dialog", clean(exactTitle)),
            (attempt, deadline) => WaitForDialogCoreAsync(role, exactTitle, attempt, deadline), token);
    }

    internal Task<GubbTestDialog> ClickAndWaitForDialogAsync(string openerId, GubbTestDialogRole role,
        string exactTitle, CancellationToken token)
    {
        ValidateDialogRequest(role, exactTitle);
        return StartValueActionAsync(new GubbTestStep("open owned dialog", clean(openerId)),
            (attempt, deadline) => ClickAndWaitForDialogCoreAsync(openerId, role, exactTitle, attempt, deadline), token);
    }

    internal Task<GubbTestDialog> ActivateMenuRowAndWaitForDialogAsync(string headerId, string exactLabel,
        GubbTestDialogRole role, string exactTitle, CancellationToken token)
    {
        ValidateDialogRequest(role, exactTitle);
        return StartValueActionAsync(new GubbTestStep("open owned dialog from menu",
            clean($"{headerId} / {exactLabel}")),
            (attempt, deadline) => ActivateMenuRowAndWaitForDialogCoreAsync(headerId, exactLabel, role,
                exactTitle, attempt, deadline), token);
    }

    private void ValidateDialogRequest(GubbTestDialogRole role, string exactTitle)
    {
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));
        ArgumentException.ThrowIfNullOrWhiteSpace(exactTitle);
        if (exactTitle.Length > 512 || exactTitle.IndexOf('\0') >= 0)
            throw new ArgumentOutOfRangeException(nameof(exactTitle), "Dialog titles are limited to 512 characters and cannot contain null characters.");
        if (!SupportsOwnedDialogs) throw new NotSupportedException("Scoped owned-dialog input is not supported by this platform.");
    }

    protected async Task<GubbTestDialog> WaitForDialogCoreAsync(GubbTestDialogRole role, string exactTitle,
        ActionAttempt attempt, CancellationToken deadline, bool reportDialogOpen = false)
    {
        Update(attempt, step => step with { Phase = "wait for exact owned dialog" });
        (string Token, string WindowId, uint SurfaceId)? pinnedWaylandDialog = null;
        while (true)
        {
            TestingRequest request = new()
            {
                DialogProtocol = "gubb-dialog-v1",
                DialogRole = role.ToString(),
                DialogTitle = exactTitle,
                WaylandKeyboardProtocol = OperatingSystem.IsLinux()
                    ? TestingProtocol.WaylandKeyboardProtocolName
                    : null
            };
            TestingObservation observation = await ExchangeAsync(request, deadline).ConfigureAwait(false);
            Update(attempt, step => step with { Status = clean(observation.Status) });
            if (observation.DialogProtocol != "gubb-dialog-v1")
                throw new NotSupportedException("The application host does not support dialog protocol 'gubb-dialog-v1'.");
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                continue;
            }
            if (observation.Status == "unsupported")
                throw new NotSupportedException(clean(observation.Detail ?? "The active dialog route is unsupported."));
            if (observation.Status != "ok" || observation.Window is not { } window ||
                observation.DialogToken is not { Length: 32 } tokenId || observation.DialogRole != role.ToString() ||
                !string.Equals(window.Title, exactTitle, StringComparison.Ordinal))
                throw new InvalidOperationException($"Dialog selection returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
            if (window.Host == "Wayland")
            {
                if (window.Handle != 0 || string.IsNullOrEmpty(window.Id) ||
                    observation.Wayland is not { SurfaceId: > 0, TitleRevision: 0 } wayland ||
                    window.Title != wayland.RequestedTitle || wayland.Marker != wayland.RequestedTitle)
                    throw new InvalidOperationException("The selected Wayland dialog has no valid authenticated child identity.");

                (string Token, string WindowId, uint SurfaceId) identity = (tokenId, window.Id, wayland.SurfaceId);
                if (pinnedWaylandDialog is { } pinned && pinned != identity)
                    throw new InvalidOperationException("The selected Wayland dialog changed identity while waiting for keyboard focus.");
                pinnedWaylandDialog ??= identity;

                bool hasKeyboardFocus = window.KeyboardFocused == true;
                bool keyboardHasEntered = wayland.KeyboardEntered;
                if (hasKeyboardFocus && keyboardHasEntered && wayland.Keyboard is null)
                    throw new NotSupportedException("The authenticated Wayland dialog does not expose its keyboard protocol.");
                if (!hasKeyboardFocus || !keyboardHasEntered || wayland.Keyboard is null)
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
            }
            else if (pinnedWaylandDialog is not null)
            {
                throw new InvalidOperationException("The selected Wayland dialog changed native identity while waiting for keyboard focus.");
            }

            VerifyDialogSelection(tokenId, observation);
            if (_dialogBinding is { } outgoing && outgoing.Token != tokenId)
                OnDialogSuperseded(outgoing.Token);
            _dialogBinding = new ClientDialogBinding(tokenId, role, exactTitle, window.Id, checked((nint)window.Handle));
            if (reportDialogOpen)
                Update(attempt, step => step with
                {
                    Status = "dialog-opened",
                    ObservedText = $"Owned dialog: {role}; title={clean(exactTitle)}"
                });
            return new GubbTestDialog(this, tokenId, role, exactTitle);
        }
    }

    protected virtual Task<GubbTestDialog> ClickAndWaitForDialogCoreAsync(string openerId,
        GubbTestDialogRole role, string exactTitle, ActionAttempt attempt, CancellationToken deadline) =>
        throw new NotSupportedException("Opening an owned dialog in one guarded action is not supported by this host.");

    protected virtual Task<GubbTestDialog> ActivateMenuRowAndWaitForDialogCoreAsync(string headerId,
        string exactLabel, GubbTestDialogRole role, string exactTitle, ActionAttempt attempt,
        CancellationToken deadline) =>
        throw new NotSupportedException("Opening an owned dialog from a menu in one guarded action is not supported by this host.");

    internal Task WaitForDialogRetirementAsync(string dialogToken, GubbTestDialogRole dialogRole, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("wait for dialog retirement", null), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "wait for scoped child retirement" });
            await WaitForDialogRetirementCoreAsync(dialogToken, dialogRole, attempt, deadline).ConfigureAwait(false);
        }, token);

    protected async Task WaitForDialogRetirementCoreAsync(string dialogToken, GubbTestDialogRole dialogRole,
        ActionAttempt? attempt, CancellationToken token, TimeSpan? timeout = null)
    {
        if (timeout is { } requestedLimit && requestedLimit <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        using CancellationTokenSource? boundedWait = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(token)
            : null;
        if (timeout is { } duration) boundedWait!.CancelAfter(duration);
        CancellationToken waitToken = boundedWait?.Token ?? token;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation;
            try
            {
                observation = await ExchangeAsync(new TestingRequest
                {
                    DialogToken = dialogToken,
                    DialogRetirementProtocol = TestingProtocol.DialogRetirementProtocolName
                }, waitToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.HasValue)
            {
                throw new TimeoutException($"The exact scoped {dialogRole} did not retire within {timeout.Value.TotalSeconds:0.###} seconds.");
            }
            if (observation.DialogProtocol != "gubb-dialog-v1")
                throw new NotSupportedException("The application host does not support dialog protocol 'gubb-dialog-v1'.");
            if (attempt is not null)
                Update(attempt, step => step with { Status = clean(observation.Status) });
            if (observation.Status is "retired" or "not-ready")
            {
                if (observation.DialogToken != dialogToken || observation.DialogRole != dialogRole.ToString())
                    throw new InvalidOperationException(observation.Status == "retired"
                        ? "The dialog retirement acknowledgement changed the exact token or role."
                        : "The live dialog changed identity while waiting for retirement.");
                if (observation.Status == "retired")
                {
                    RetireDialogBinding(dialogToken);
                    return;
                }
            }
            else
            {
                throw new InvalidOperationException($"Scoped dialog retirement returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
            }
            try { await Task.Delay(ObservationInterval, waitToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.HasValue)
            {
                throw new TimeoutException($"The exact scoped {dialogRole} did not retire within {timeout.Value.TotalSeconds:0.###} seconds.");
            }
        }
    }

    internal Task<GubbTestOwnedDialogInputFacts> ReadOwnedDialogInputFactsAsync(string dialogToken,
        CancellationToken token)
    {
        if (!SupportsOwnedDialogs)
            throw new NotSupportedException("Owned-dialog native input facts are currently supported only on Win32.");
        if (!MatchesDialogRole(dialogToken, GubbTestDialogRole.MessageBox.ToString()))
            throw new InvalidOperationException("Native input facts are available only for the selected message box.");
        return StartValueActionAsync(new GubbTestStep("read owned message-box input facts", null),
            async (attempt, deadline) =>
            {
                Update(attempt, step => step with { Phase = "verify exact owned message-box route" });
                GubbTestOwnedDialogInputFacts facts = await ReadOwnedDialogInputFactsCoreAsync(dialogToken,
                    attempt, deadline).ConfigureAwait(false);
                Update(attempt, step => step with
                {
                    ObservedText = clean($"child={facts.ChildHandle:X}; owner={facts.OwnerHandle:X}; " +
                        $"childEnabled={facts.ChildEnabled}; ownerEnabled={facts.OwnerEnabled}; " +
                        $"ownerInputBlocked={facts.OwnerInputBlocked}; " +
                        $"threads={facts.ChildThreadId}/{facts.OwnerThreadId}")
                });
                return facts;
            }, token);
    }

    protected virtual Task<GubbTestOwnedDialogInputFacts> ReadOwnedDialogInputFactsCoreAsync(string dialogToken,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Owned-dialog native input facts are currently supported only on Win32.");

    protected virtual bool SupportsOwnedDialogs => false;

    protected virtual Task<GubbTestWindowGeometry> ReadWindowGeometryCoreAsync(TestingWindow window,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Projected main-window geometry is currently available only on Win32.");

    protected virtual Task<GubbTestScreenshot> CaptureScreenshotCoreAsync(GubbTestWindowGeometry expectedGeometry,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Main-window screenshots are not available for this window host.");

    protected virtual Task<GubbTestCaptionButtonReceipt> ReadCaptionButtonHitCoreAsync(
        GubbTestCaptionButton button, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Exact Gubb-drawn caption hit checks are currently available only on Win32.");

    protected virtual Task<GubbTestCaptionBoundaryReceipt> ReadGroupedCaptionBoundaryHitsCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Grouped Gubb-drawn caption boundary checks are currently available only on Win32.");

    protected virtual Task<GubbTestCaptionMinimiseReceipt> MinimiseCaptionCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Gubb-drawn Minimise actions are currently available only on Win32.");

    protected virtual Task<GubbTestCaptionMoveReceipt> MoveGroupedCaptionWindowCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Grouped Gubb-drawn title movement is currently available only on Win32.");

    protected virtual Task<GubbTestToolTipProofTarget> RunToolTipProofCoreAsync(ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The opted-in tool-tip lifecycle proof is currently available only on Win32.");

    protected virtual Task WaitForToolTipTargetRemovalCoreAsync(GubbTestToolTipProofTarget target,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The opted-in tool-tip lifecycle proof is currently available only on Win32.");

    protected virtual Task RefuseStaleToolTipTargetCoreAsync(GubbTestToolTipProofTarget target,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The opted-in tool-tip lifecycle proof is currently available only on Win32.");

    protected virtual Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Physical Gubb-drawn caption actions are not supported by this test host.");

    protected virtual Task<GubbTestCaptionThemeSwitchProofReceipt> RunCaptionThemeSwitchProofCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The held-caption theme-switch proof is currently available only on Win32.");

    protected virtual Task<GubbTestWaylandCaptionThemeSwitchProofReceipt> RunWaylandCaptionThemeSwitchProofCoreAsync(
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The held-caption theme-switch proof is currently available only on Linux Wayland.");

    protected virtual Task<GubbTestCaptionButtonActionReceipt> CancelCaptionButtonDragCoreAsync(
        GubbTestCaptionButton button, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Physical Gubb-drawn caption actions are not supported by this test host.");

    protected virtual Task ActivateCaptionCloseCoreAsync(ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Physical Gubb-drawn caption actions are not supported by this test host.");

    protected virtual Task ActivateOwnedMessageBoxCaptionCloseCoreAsync(string dialogToken,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Owned MessageBox caption Close input is currently available only on Win32.");

    protected virtual Task<GubbTestWindowGeometry> ResizeRightEdgeCoreAsync(double targetContentWidth,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Native right-edge window resizing is not supported by this test host.");

    protected virtual Task<GubbTestWindowGeometry> ResizeRightEdgeCoreAsync(double targetContentWidth,
        GubbTestOutlineResizeOutcome outcome, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Gubb-drawn outline resizing is currently available only on Win32.");

    protected virtual Task RequestMainWindowCloseCoreAsync(ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Normal main-window close requests are currently available only on Win32.");

    protected virtual Task RequestOwnedWindowCloseCoreAsync(TestingOwnedWindowScope scope,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Owned-window close is currently available only on native test drivers.");

    protected virtual void VerifyDialogSelection(string token, TestingObservation observation)
    {
        throw new NotSupportedException("Scoped owned-dialog input is not supported by this platform.");
    }

    protected nint DialogHandle(string dialogToken)
    {
        if (_dialogBinding is not { } binding || !string.Equals(binding.Token, dialogToken, StringComparison.Ordinal))
            throw new InvalidOperationException("The scoped dialog token is stale or belongs to another child.");
        return binding.Handle;
    }

    protected bool MatchesDialogWindow(string dialogToken, TestingWindow window) =>
        _dialogBinding is { } binding && string.Equals(binding.Token, dialogToken, StringComparison.Ordinal) &&
        window.Id == binding.WindowId && window.Handle == binding.Handle && window.Title == binding.Title;

    protected bool MatchesDialogRole(string dialogToken, string? role) =>
        _dialogBinding is { } binding && string.Equals(binding.Token, dialogToken, StringComparison.Ordinal) &&
        string.Equals(role, binding.Role.ToString(), StringComparison.Ordinal);

    protected (string Token, GubbTestDialogRole Role, string WindowId, string Title)? CurrentDialogForCleanup =>
        _dialogBinding is { } binding
            ? (binding.Token, binding.Role, binding.WindowId, binding.Title)
            : null;

    protected bool IsExactRetiredDialogToken(string dialogToken) =>
        _retiredDialogTokenOrder.Contains(dialogToken);

    private void RetireDialogBinding(string token)
    {
        if (_dialogBinding is { } binding && string.Equals(binding.Token, token, StringComparison.Ordinal))
            _dialogBinding = null;
        if (!_retiredDialogTokenOrder.Contains(token))
        {
            _retiredDialogTokenOrder.Enqueue(token);
            if (_retiredDialogTokenOrder.Count > MaximumRetiredDialogTokens)
                _retiredDialogTokenOrder.Dequeue();
        }
        OnDialogRetired(token);
    }

    protected virtual void OnDialogSuperseded(string token) { }
    protected virtual void OnDialogRetired(string token) { }
    protected virtual Task OnOwnedWindowRetiredAsync(TestingOwnedWindowScope scope, ActionAttempt attempt,
        CancellationToken deadline) => Task.CompletedTask;

    protected nint OwnerWindowHandle => WindowInfo is { Handle: not 0 } info ? checked((nint)info.Handle) :
        throw new InvalidOperationException("The owner window has not been observed.");

    internal Task ClickAsync(string id, CancellationToken token) => ClickAsync(id, null, token);

    internal Task ClickTargetAsync(GubbTestTarget target, CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        string? id = exactTarget.Id;
        return StartActionAsync(new GubbTestStep("click inspected target", id is null ? null : clean(id)),
            (attempt, deadline) => ClickAsync(id, null, null, null, attempt, deadline),
            token, exactTarget: exactTarget);
    }

    internal Task ClickTargetRegionAsync(GubbTestTarget target, string key, CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (key.Length > ControlInspectionLimits.MaximumNameLength || key.IndexOf('\0') >= 0)
            throw new ArgumentException("The region key is invalid or exceeds the supported length.", nameof(key));

        string? id = exactTarget.Id;
        return StartActionAsync(new GubbTestStep("click inspected control region", id is null ? null : clean(id))
            {
                RequestedRegionKey = clean(key),
                ElementIdentity = exactTarget.Reference.Identity,
                ElementAttachment = exactTarget.Reference.Attachment,
                ElementWindowId = clean(exactTarget.Reference.WindowId)
            },
            (attempt, deadline) => ClickAsync(id, null, null, null, attempt, deadline),
            token, exactTarget: exactTarget, requestedRegionKey: key);
    }

    internal Task DragControlTargetAsync(GubbTestTarget target, (double X, double Y) start,
        string? region, (double X, double Y)[] moves, int? interruptAfter,
        Func<int, GubbTestControlDetails, bool> reached, CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        ArgumentNullException.ThrowIfNull(moves);
        ArgumentNullException.ThrowIfNull(reached);
        if (interruptAfter is not (null or 0 or 1) ||
            interruptAfter == 0 && moves.Length != 0 ||
            interruptAfter == 1 && moves.Length != 2)
            throw new ArgumentException("An immediate interruption has no moves. An interruption after one captured move needs one post-cancel point.", nameof(interruptAfter));

        var drag = new ControlDrag(exactTarget, start, moves, interruptAfter, reached);
        return StartActionAsync(new GubbTestStep("drag exact custom-control target", exactTarget.Id is null ? null : clean(exactTarget.Id))
        {
            RequestedRegionKey = region is null ? null : clean(region),
            ElementIdentity = exactTarget.Reference.Identity,
            ElementAttachment = exactTarget.Reference.Attachment,
            ElementWindowId = clean(exactTarget.Reference.WindowId)
        },
            (attempt, deadline) => DragControlCoreAsync(drag, attempt, deadline), token,
            exactTarget: exactTarget, requestedRegionKey: region);
    }

    private GubbTestExactTarget ValidateExactTarget(GubbTestTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        GubbTestExactTarget exactTarget = target.ExactTarget;
        if (!ReferenceEquals(exactTarget.Session, this))
            throw new InvalidOperationException("The inspected target belongs to another UiPilot session.");
        return exactTarget;
    }

    internal Task ClickAsync(string id, string? dialogToken, CancellationToken token) =>
        ClickAsync(id, dialogToken, null, null, token);

    internal Task ClickAsync(string id, string? dialogToken, string? dialogPart, string? dialogLabel, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("click", clean(id)),
            (attempt, deadline) => ClickAsync(id, dialogToken, dialogPart, dialogLabel, attempt, deadline), token);

    internal Task ClickAsync(string id, string? dialogToken, string? dialogPart, string? dialogLabel,
        long? anchoredPopupRootIdentity, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("click", clean(id)),
            (attempt, deadline) => ClickAsync(id, dialogToken, dialogPart, dialogLabel, attempt, deadline),
            token, anchoredPopupRootIdentity);

    internal Task<GubbTestAnchoredPopupScope> OpenAnchoredPopupAsync(CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("open anchored popup scope", null), async (attempt, deadline) =>
        {
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest
                {
                    AnchoredPopupRootIdentity = 0
                }, attempt, deadline, recordText: false).ConfigureAwait(false);
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status != "ok" || observation.Window is null ||
                    observation.AnchoredPopupRootIdentity is not > 0)
                    throw new InvalidOperationException("The current window has no admitted anchored popup root to scope.");
                return new GubbTestAnchoredPopupScope(this, observation.AnchoredPopupRootIdentity.Value);
            }
        }, token);

    internal Task<double> WheelElementAsync(string id, GubbTestWheelAxis axis, int amount,
        long? anchoredPopupRootIdentity, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (!Enum.IsDefined(axis)) throw new ArgumentOutOfRangeException(nameof(axis));
        if (amount is < -8 or > 8 || amount == 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "Wheel input must be between -8 and -1 or 1 and 8.");
        return StartValueActionAsync(new GubbTestStep("wheel", clean(id))
        {
            WheelAxis = axis.ToString(),
            WheelDetents = amount
        },
            (attempt, deadline) => WheelElementCoreAsync(id, axis, amount, attempt, deadline), token,
            anchoredPopupRootIdentity);
    }

    internal Task<GubbTestPromptAction> ObservePromptActionAsync(string actionId, string label, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read in-client prompt action", clean(actionId)), async (attempt, deadline) =>
        {
            TestingRequest request = ElementRequest("gubb-dialog-prompt-action", "PromptAction", label,
                dialogPartIdentity: null, dialogActionId: actionId);
            TestingObservation observation;
            while (true)
            {
                observation = await ObserveAsync(request, attempt, deadline).ConfigureAwait(false);
                if (observation != new TestingObservation("not-ready")) break;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
            if (observation.Status != "ok")
                throw new InvalidOperationException("The requested prompt action was not ready for observation.");
            if (observation.Window is not { } window || !IsPromptActionHost(window, observation) ||
                observation.Element is not { Enabled: true, Visible: true, HitX: not null, HitY: not null,
                    PromptActionCandidate: true, PromptActionId: { } observedActionId,
                    DialogPartIdentity: { Length: > 0 and <= 256 } identity } element ||
                observedActionId != actionId || element.Left is not double left || element.Top is not double top ||
                element.Width is not double width || width <= 0 || element.Height is not double height || height <= 0)
                throw new InvalidOperationException("The requested prompt action did not produce an exact visible current-action observation.");
            return new GubbTestPromptAction(this, identity, actionId, label, window, element);
        }, token);

    internal Task ClickPromptActionAsync(GubbTestPromptAction action, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("click", "gubb-dialog-prompt-action"),
            (attempt, deadline) => ClickPromptActionCoreAsync(action, attempt, deadline), token);

    private static bool IsPromptActionHost(TestingWindow window, TestingObservation observation) =>
        (window.Host == "Win32" && window.Handle != 0) ||
        (window.Host == "Wayland" && window.Handle == 0 && observation.Wayland is { SurfaceId: > 0 });

    internal Task PressAsync(GubbTestKey key, CancellationToken token) => PressAsync(key, null, token);

    internal Task PressAsync(GubbTestKey key, string? dialogToken, CancellationToken token) =>
        PressAsync(key, dialogToken, null, token);

    internal Task PressAsync(GubbTestKey key, string? dialogToken, long? anchoredPopupRootIdentity,
        CancellationToken token)
    {
        ushort code = KeyCode(key);
        return StartActionAsync(new GubbTestStep("press", key.ToString()),
            (attempt, deadline) => PressAsync(key, code, dialogToken, attempt, deadline), token,
            anchoredPopupRootIdentity);
    }

    internal Task PressOwnedAsync(TestingOwnedWindowScope scope, GubbTestKey key, CancellationToken token)
    {
        ushort code = KeyCode(key);
        return StartActionAsync(new GubbTestStep("press owned-window key", key.ToString()),
            (attempt, deadline) => PressAsync(key, code, null, attempt, deadline), token,
            ownedWindowScope: scope);
    }

    internal Task ExpectTextOwnedAsync(TestingOwnedWindowScope scope, string id, string expected,
        CancellationToken token) => StartActionAsync(new GubbTestStep("expect owned-window text", clean(id))
        { ExpectedText = clean(expected) },
        (attempt, deadline) => ExpectTextAsync(id, expected, null, null, null, attempt, deadline),
        token, ownedWindowScope: scope);

    internal Task ExpectFocusedOwnedAsync(TestingOwnedWindowScope scope, string id,
        CancellationToken token) => StartActionAsync(new GubbTestStep("expect owned-window focus", clean(id)),
        (attempt, deadline) => ExpectFocusedAsync(id, null, null, null, attempt, deadline),
        token, ownedWindowScope: scope);

    internal Task TypeOwnedTextAsync(TestingOwnedWindowScope scope, string id, string text,
        CancellationToken token) => TypeTextAsync(id, text, null, null, null, null, token,
            exactTarget: null, ownedWindowScope: scope);

    internal Task HoldKeyAsync(GubbTestKey key, TimeSpan duration, string? dialogToken, CancellationToken token)
    {
        ValidateHeldKey(key, duration);

        return StartActionAsync(new GubbTestStep("hold key", key.ToString()),
            (attempt, deadline) => HoldKeyCoreAsync(key, duration, dialogToken, attempt, deadline), token);
    }

    internal Task HoldShiftRightAsync(TimeSpan duration, CancellationToken token)
    {
        ValidateHeldKey(GubbTestKey.Right, duration);

        return StartActionAsync(new GubbTestStep("hold chord", "Shift+Right"),
            (attempt, deadline) => HoldShiftRightCoreAsync(duration, attempt, deadline), token);
    }

    internal Task<GubbTestAnchoredPopupScope> HoldKeyIntoAnchoredPopupAsync(GubbTestKey key, TimeSpan duration,
        string focusedElementId, CancellationToken token)
    {
        ValidateHeldKey(key, duration);
        return StartValueActionAsync(new GubbTestStep("hold key into anchored popup", key.ToString()),
            (attempt, deadline) => HoldKeyIntoAnchoredPopupCoreAsync(key, duration, focusedElementId,
                attempt, deadline), token);
    }

    private static void ValidateHeldKey(GubbTestKey key, TimeSpan duration)
    {
        if (key is not (GubbTestKey.Left or GubbTestKey.Right or GubbTestKey.Up or GubbTestKey.Down or
            GubbTestKey.PageUp or GubbTestKey.PageDown or GubbTestKey.Backspace))
            throw new ArgumentOutOfRangeException(nameof(key), "Held input is supported for movement keys and Backspace.");
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        if (duration > TimeSpan.FromSeconds(3))
            throw new ArgumentOutOfRangeException(nameof(duration), "A held key is limited to three seconds.");
    }

    internal Task PressTerminalEscapeAsync(CancellationToken token) =>
        StartActionAsync(new GubbTestStep("press", GubbTestKey.Escape.ToString()), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "press terminal Escape" });
            await PressAsync(GubbTestKey.Escape, KeyCode(GubbTestKey.Escape), null, attempt, deadline,
                () => UserCloseAttempted = true).ConfigureAwait(false);
            UserCloseRequested = true;
            Update(attempt, step => step with { Phase = "complete", Status = "user-close-requested" });
        }, token);

    private static ushort KeyCode(GubbTestKey key) => key switch
    {
            GubbTestKey.Digit7 => 0x37,
            GubbTestKey.Z => 0x5A,
            GubbTestKey.Enter => 0x0D,
            GubbTestKey.Escape => 0x1B,
            GubbTestKey.Tab => 0x09,
            GubbTestKey.Left => 0x25,
            GubbTestKey.Up => 0x26,
            GubbTestKey.Right => 0x27,
            GubbTestKey.Down => 0x28,
            GubbTestKey.F2 => 0x71,
            GubbTestKey.F3 => 0x72,
            GubbTestKey.F6 => 0x75,
            GubbTestKey.F8 => 0x77,
            GubbTestKey.F10 => 0x79,
            GubbTestKey.Space => 0x20,
            GubbTestKey.Home => 0x24,
            GubbTestKey.End => 0x23,
            GubbTestKey.PageUp => 0x21,
            GubbTestKey.PageDown => 0x22,
            GubbTestKey.Backspace => 0x08,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };

    internal Task PressChordAsync(GubbTestChord chord, CancellationToken token) => PressChordAsync(chord, null, token);

    internal Task PressChordAsync(GubbTestChord chord, string? dialogToken, CancellationToken token) =>
        PressChordAsync(chord, dialogToken, anchoredPopupRootIdentity: null, token);

    internal Task PressChordAsync(GubbTestChord chord, string? dialogToken, long? anchoredPopupRootIdentity,
        CancellationToken token)
    {
        if (!Enum.IsDefined(chord)) throw new ArgumentOutOfRangeException(nameof(chord));
        return StartActionAsync(new GubbTestStep("press chord", chord.ToString()),
            (attempt, deadline) => PressChordAsync(chord, dialogToken, attempt, deadline), token,
            anchoredPopupRootIdentity);
    }

    internal Task TypeTextAsync(string id, string text, CancellationToken token) => TypeTextAsync(id, text, null, token);

    internal Task TypeTargetTextAsync(GubbTestTarget target, string text, CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        return TypeTextAsync(exactTarget.Id, text, null, null, null, null, token, exactTarget);
    }

    internal Task HoldComboBoxEditorBackspaceAsync(GubbTestTarget target, TimeSpan duration,
        CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        if (exactTarget.Reference.ComboBoxOwner is null)
            throw new InvalidOperationException("Held Backspace requires the current exact editable ComboBox target.");
        ValidateHeldKey(GubbTestKey.Backspace, duration);

        return StartActionAsync(new GubbTestStep("hold key", GubbTestKey.Backspace.ToString()),
            (attempt, deadline) => HoldKeyCoreAsync(GubbTestKey.Backspace, duration, null, attempt, deadline),
            token, exactTarget: exactTarget);
    }

    internal Task TypeTextAsync(string id, string text, string? dialogToken, CancellationToken token) =>
        TypeTextAsync(id, text, dialogToken, null, null, token);

    internal Task TypeTextAsync(string id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, CancellationToken token) =>
        TypeTextAsync(id, text, dialogToken, dialogPart, dialogLabel, anchoredPopupRootIdentity: null, token);

    internal Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, long? anchoredPopupRootIdentity, CancellationToken token)
        => TypeTextAsync(id, text, dialogToken, dialogPart, dialogLabel, anchoredPopupRootIdentity, token, null);

    private Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, long? anchoredPopupRootIdentity, CancellationToken token,
        GubbTestExactTarget? exactTarget, TestingOwnedWindowScope? ownedWindowScope = null)
    {
        if (string.IsNullOrEmpty(id) && exactTarget is null) throw new ArgumentException("A control ID is required.", nameof(id));
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumTypedCharacters)
            throw new ArgumentOutOfRangeException(nameof(text), $"Typed text is limited to {MaximumTypedCharacters} characters.");
        for (int index = 0; index < text.Length; index++)
        {
            char value = text[index];
            if (value is not (>= '\u0020' and <= '\u007E') and not (>= '\u00A0' and <= '\u00FF'))
                throw new ArgumentException("Typed text accepts printable ASCII and Latin-1 characters only.", nameof(text));
        }
        return StartActionAsync(new GubbTestStep("type text", id is null ? null : clean(id)),
            (attempt, deadline) => TypeTextAsync(id, text, dialogToken, dialogPart, dialogLabel, attempt, deadline),
            token, anchoredPopupRootIdentity, exactTarget, ownedWindowScope: ownedWindowScope);
    }

    internal Task ExpectTextAsync(string id, string expected, CancellationToken token) => ExpectTextAsync(id, expected, null, token);

    internal Task ExpectTextAsync(string id, string expected, string? dialogToken, CancellationToken token) =>
        ExpectTextAsync(id, expected, dialogToken, null, null, token);

    internal Task ExpectTextAsync(string id, string expected, string? dialogToken, string? dialogPart,
        string? dialogLabel, CancellationToken token) =>
        ExpectTextAsync(id, expected, dialogToken, dialogPart, dialogLabel, anchoredPopupRootIdentity: null, token);

    internal Task ExpectTextAsync(string id, string expected, string? dialogToken, string? dialogPart,
        string? dialogLabel, long? anchoredPopupRootIdentity, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("expect text", clean(id)) { ExpectedText = clean(expected) },
            (attempt, deadline) => ExpectTextAsync(id, expected, dialogToken, dialogPart, dialogLabel, attempt, deadline),
            token, anchoredPopupRootIdentity);

    internal Task<GubbTestTextState> ReadTextStateAsync(string id, CancellationToken token) => ReadTextStateAsync(id, null, token);

    internal Task<GubbTestTextEditorScrollFingerprintState> ReadTextEditorScrollFingerprintAsync(string id, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read private TextEditor scroll state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe TextEditor viewport and offset" });
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest(id)
                {
                    TextEditorScrollProtocol = TestingProtocol.TextEditorScrollProtocolName
                }, attempt, deadline, allowUnsupported: true, recordText: false).ConfigureAwait(false);

                if (observation.Status == "missing") throw new InvalidOperationException($"No live control has ID '{clean(id)}'.");
                if (observation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollProtocolName)
                    throw new NotSupportedException("The application host does not support the private TextEditor scroll observation.");
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status == "unsupported")
                    throw new NotSupportedException(clean(observation.Detail ?? "The target does not support private TextEditor scroll observation."));
                if (observation.Status != "ok" || observation.TextEditorScroll is not { } state || observation.Window is null)
                    throw new InvalidDataException("The host accepted private TextEditor scroll observation without returning a bounded snapshot.");
                if (!double.IsFinite(state.ViewportWidth) || state.ViewportWidth <= 0 ||
                    !double.IsFinite(state.ViewportHeight) || state.ViewportHeight <= 0 ||
                    !double.IsFinite(state.ViewportClipLeft) || !double.IsFinite(state.ViewportClipTop) ||
                    !double.IsFinite(state.ViewportClipWidth) || state.ViewportClipWidth <= 0 ||
                    !double.IsFinite(state.ViewportClipHeight) || state.ViewportClipHeight <= 0 ||
                    !double.IsFinite(state.ViewportLeft) || !double.IsFinite(state.ViewportTop) ||
                    !double.IsFinite(state.VerticalOffset) || !double.IsFinite(state.VerticalUpperBound) ||
                    state.VerticalOffset < 0 || state.VerticalUpperBound < state.VerticalOffset ||
                    state.TextLength < 0 || state.TextLength > TestingProtocol.MaximumPrivateEditorTextLength ||
                    state.TextFingerprint is null || state.TextFingerprint.Length != 64 ||
                    state.TextFingerprint.Any(character => !Uri.IsHexDigit(character)))
                    throw new InvalidDataException("The host returned invalid private TextEditor viewport or scroll geometry.");
                ValidateBound(state.HorizontalOffset, state.HorizontalUpperBound);
                ValidateBar(state.VerticalBarVisible, state.VerticalTrack, state.VerticalThumb);
                ValidateBar(state.HorizontalBarVisible, state.HorizontalTrack, state.HorizontalThumb);
                Update(attempt, step => step with { ObservedText = string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"vertical offset {state.VerticalOffset:F3} / {state.VerticalUpperBound:F3}") });
                return new GubbTestTextEditorScrollFingerprintState(state.ViewportLeft, state.ViewportTop,
                    state.ViewportWidth, state.ViewportHeight, state.ViewportClipLeft, state.ViewportClipTop,
                    state.ViewportClipWidth, state.ViewportClipHeight, state.VerticalOffset, state.VerticalUpperBound,
                    state.PointerX, state.PointerY, state.ElementAttachment, state.ContentRevision,
                    state.LayoutRevision, state.TextLength, state.TextFingerprint);
            }
        }, token);

    internal Task<GubbTestTextEditorHighlightingState> ReadTextEditorHighlightingAsync(string id,
        IReadOnlyList<int> positions, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(positions);
        if (positions.Count > TestingProtocol.MaximumTextEditorHighlightingPositions)
            throw new ArgumentOutOfRangeException(nameof(positions), "Highlighting observation is limited to 32 UTF-16 positions.");
        int[] requested = positions.ToArray();
        if (requested.Any(position => position < 0)) throw new ArgumentOutOfRangeException(nameof(positions));
        return StartValueActionAsync(new GubbTestStep("read TextEditor highlighting snapshot", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe stored TextEditor highlighting snapshot" });
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest(id)
                {
                    TextEditorHighlightingProtocol = TestingProtocol.TextEditorHighlightingProtocolName,
                    TextEditorHighlightingPositions = requested
                }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowOverflow: true,
                    allowStale: true, allowClosed: true, recordText: false).ConfigureAwait(false);
                if (observation.Status == "missing") throw new InvalidOperationException($"No live control has ID '{clean(id)}'.");
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.TextEditorHighlightingProtocol != TestingProtocol.TextEditorHighlightingProtocolName)
                    throw new NotSupportedException("The application host does not support text-editor highlighting observation protocol 'gubb-text-editor-highlighting-v1'.");
                if (observation.Status == "unsupported")
                    throw new NotSupportedException(clean(observation.Detail ?? "The current control does not support TextEditor highlighting observation."));
                if (observation.Status != "ok" || observation.Element is not { Kind: "TextEditor" } ||
                    observation.TextEditorHighlighting is not { } state ||
                    !IsValidTextEditorHighlightingState(state, requested))
                    throw new InvalidDataException("The host accepted highlighting observation without returning its snapshot.");
                var samples = state.Positions.Select(position =>
                    new GubbTestTextEditorHighlightingPosition(position.Utf16Index, position.Foreground)).ToArray();
                return new GubbTestTextEditorHighlightingState(state.Appearance, state.Profile, state.Palette,
                    state.Utf16Length, state.Diagnostic, Array.AsReadOnly(samples));
            }
        }, token);
    }

    private static bool IsValidTextEditorHighlightingState(TestingTextEditorHighlightingState state, int[] requested)
    {
        if (state.Appearance is not ("Unspecified" or "Light" or "Dark") ||
            state.Profile is not ("off" or "custom" or "built-in") || state.Utf16Length < 0 ||
            state.Positions is null || state.Positions.Count != requested.Length)
            return false;
        if (state.Profile == "built-in" ? state.Palette is not ("Light" or "Dark") : state.Palette is not null)
            return false;
        for (int index = 0; index < requested.Length; index++)
        {
            TestingTextEditorHighlightingPosition? sample = state.Positions[index];
            if (sample is null || sample.Utf16Index != requested[index] || sample.Utf16Index > state.Utf16Length)
                return false;
            if (sample.Foreground is { } foreground &&
                (foreground.Length != 7 || foreground[0] != '#' ||
                 foreground.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEF") >= 0))
                return false;
        }
        return true;
    }

    private static void ValidateBound(double offset, double upperBound)
    {
        if (!double.IsFinite(offset) || !double.IsFinite(upperBound) || offset < 0 || upperBound < offset)
            throw new InvalidDataException("The host returned invalid TextEditor horizontal scroll bounds.");
    }

    private static void ValidateBar(bool visible, TestingGeometry? track, TestingGeometry? thumb)
    {
        if (!visible && (track is not null || thumb is not null))
            throw new InvalidDataException("The host returned incomplete TextEditor scrollbar geometry.");
        foreach (TestingGeometry? geometry in new[] { track, thumb })
            if (geometry is not null && (!double.IsFinite(geometry.Left) || !double.IsFinite(geometry.Top) ||
                !double.IsFinite(geometry.Width) || geometry.Width <= 0 || !double.IsFinite(geometry.Height) || geometry.Height <= 0 ||
                !double.IsFinite(geometry.ClipLeft) || !double.IsFinite(geometry.ClipTop) ||
                !double.IsFinite(geometry.ClipWidth) || geometry.ClipWidth <= 0 ||
                !double.IsFinite(geometry.ClipHeight) || geometry.ClipHeight <= 0))
                throw new InvalidDataException("The host returned invalid TextEditor scrollbar geometry.");
    }

    private static GubbTestTextEditorScrollBar? PublicBar(TestingGeometry? track, TestingGeometry? thumb) =>
        track is null || thumb is null ? null : new(PublicGeometry(track), PublicGeometry(thumb));

    private static GubbTestGeometry PublicGeometry(TestingGeometry geometry) =>
        new(geometry.Left, geometry.Top, geometry.Width, geometry.Height, geometry.ClipLeft,
            geometry.ClipTop, geometry.ClipWidth, geometry.ClipHeight);

    private static TestingRequest TextEditorDriverRequest(string id) =>
        new(id) { TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName };

    internal Task<GubbTestTextEditorScrollState> ReadPublicTextEditorScrollAsync(string id,
        long? anchoredPopupRootIdentity, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read TextEditor viewport and scroll state", clean(id)), async (attempt, deadline) =>
        {
            while (true)
            {
                TestingObservation observation = await ObserveAsync(TextEditorDriverRequest(id), attempt, deadline,
                    allowUnsupported: true, recordText: false).ConfigureAwait(false);
                if (observation.Status == "missing") throw new InvalidOperationException($"No live control has ID '{clean(id)}'.");
                if (observation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName)
                    throw new NotSupportedException("The application host does not support typed TextEditor scroll observation.");
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status == "unsupported") throw new NotSupportedException(clean(observation.Detail ?? "The target is not an ordinary TextEditor."));
                if (observation.Status != "ok" || observation.TextEditorScroll is not { } state || observation.Window is null)
                    throw new InvalidDataException("The host accepted typed TextEditor scroll observation without a bounded snapshot.");
                ValidateScrollSnapshot(state, requireFingerprint: false);
                return new GubbTestTextEditorScrollState(state.ViewportLeft, state.ViewportTop,
                    state.ViewportWidth, state.ViewportHeight, state.ViewportClipLeft, state.ViewportClipTop,
                    state.ViewportClipWidth, state.ViewportClipHeight, state.WordWrap, state.VerticalBarVisible,
                    state.HorizontalBarVisible, state.HorizontalOffset, state.HorizontalUpperBound,
                    state.VerticalOffset, state.VerticalUpperBound, PublicBar(state.VerticalTrack, state.VerticalThumb),
                    PublicBar(state.HorizontalTrack, state.HorizontalThumb), state.TextLength);
            }
        }, token, anchoredPopupRootIdentity);

    private static void ValidateScrollSnapshot(TestingTextEditorScrollState state, bool requireFingerprint)
    {
        if (!double.IsFinite(state.ViewportWidth) || state.ViewportWidth <= 0 ||
            !double.IsFinite(state.ViewportHeight) || state.ViewportHeight <= 0 ||
            !double.IsFinite(state.ViewportClipLeft) || !double.IsFinite(state.ViewportClipTop) ||
            !double.IsFinite(state.ViewportClipWidth) || state.ViewportClipWidth <= 0 ||
            !double.IsFinite(state.ViewportClipHeight) || state.ViewportClipHeight <= 0 ||
            !double.IsFinite(state.ViewportLeft) || !double.IsFinite(state.ViewportTop) ||
            !double.IsFinite(state.VerticalOffset) || !double.IsFinite(state.VerticalUpperBound) ||
            state.VerticalOffset < 0 || state.VerticalUpperBound < state.VerticalOffset ||
            !double.IsFinite(state.HorizontalOffset) || !double.IsFinite(state.HorizontalUpperBound) ||
            state.HorizontalOffset < 0 || state.HorizontalUpperBound < state.HorizontalOffset ||
            state.TextLength < 0 || requireFingerprint && state.TextLength > TestingProtocol.MaximumPrivateEditorTextLength ||
            requireFingerprint && (state.TextFingerprint is null || state.TextFingerprint.Length != 64 ||
                state.TextFingerprint.Any(character => !Uri.IsHexDigit(character))))
            throw new InvalidDataException("The host returned invalid TextEditor viewport or scroll geometry.");
        ValidateBar(state.VerticalBarVisible, state.VerticalTrack, state.VerticalThumb);
        ValidateBar(state.HorizontalBarVisible, state.HorizontalTrack, state.HorizontalThumb);
    }

    internal Task MiddleClickTextEditorAsync(string id, double x, double y, bool editorRelative, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("private TextEditor middle click", clean(id)),
            (attempt, deadline) => MiddleClickTextEditorCoreAsync(id, x, y, editorRelative, attempt, deadline), token);

    internal Task DoubleClickTextEditorAsync(string id, double x, double y, bool editorRelative, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("TextEditor double click", clean(id)),
            (attempt, deadline) => DoubleClickTextEditorCoreAsync(id, x, y, editorRelative, attempt, deadline), token);

    internal Task DragTextEditorSelectionAsync(string id, double startX, double startY, double endX, double endY,
        bool editorRelative, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("TextEditor selection drag", clean(id)),
            (attempt, deadline) => DragTextEditorSelectionCoreAsync(id, startX, startY, endX, endY,
                editorRelative, attempt, deadline), token);

    internal Task MovePointerWithinTextEditorAsync(string id, double x, double y, bool editorRelative, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("private TextEditor pointer move", clean(id)),
            (attempt, deadline) => MovePointerWithinTextEditorCoreAsync(id, x, y, editorRelative, attempt, deadline), token);

    internal Task MovePointerToAsync(string id, TimeSpan duration, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("move pointer to element", clean(id)),
            (attempt, deadline) => MovePointerToCoreAsync(id, duration, attempt, deadline), token);

    internal Task ClickTextEditorScrollTrackAsync(string id, GubbTestScrollOrientation orientation,
        double x, double y, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("private TextEditor scrollbar track click", clean(id)),
            (attempt, deadline) => ClickTextEditorScrollTrackCoreAsync(id, orientation, x, y, attempt, deadline), token);

    internal Task DragTextEditorScrollThumbAsync(string id, GubbTestScrollOrientation orientation,
        double startX, double startY, double endX, double endY, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("private TextEditor scrollbar thumb drag", clean(id)),
            (attempt, deadline) => DragTextEditorScrollThumbCoreAsync(id, orientation, startX, startY,
                endX, endY, attempt, deadline), token);

    internal Task<GubbTestComboBoxPopupRow> ReadComboBoxPopupRowAsync(string id, string label, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("resolve private ComboBox popup row", clean(id)), async (attempt, deadline) =>
        {
            TestingObservation observation;
            while (true)
            {
                observation = await ObserveAsync(new TestingRequest(id)
                {
                    ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
                    ComboBoxPopupLabel = label
                }, attempt, deadline, allowUnsupported: true, recordText: false).ConfigureAwait(false);
                if (observation.Status != "not-ready") break;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
            if (observation.ComboBoxPopupProtocol != TestingProtocol.ComboBoxPopupV1)
                throw new NotSupportedException("The application host does not support the private ComboBox popup case.");
            if (observation.Status != "ok" || observation.ComboBoxPopup is not { Rows.Count: 1 } popup || observation.Window is null)
                throw new InvalidOperationException($"The exact ComboBox popup row could not be resolved: {clean(observation.Status)}. {CleanNullable(observation.Detail)}");
            TestingComboBoxPopupRow row = popup.Rows[0];
            return new GubbTestComboBoxPopupRow(id, popup.OwnerIdentity, popup.OwnerAttachment, popup.PopupGeneration,
                popup.TentativeIndex, row.Index,
                row.Label, row.RowAttachment, row.Left, row.Top, row.Width, row.Height,
                row.ClipLeft, row.ClipTop, row.ClipWidth, row.ClipHeight,
                row.AncestorClipLeft, row.AncestorClipTop, row.AncestorClipWidth, row.AncestorClipHeight,
                row.HitX, row.HitY);
        }, token);

    internal Task PressComboBoxPopupKeyAsync(string id, long ownerIdentity, long ownerAttachment, long popupGeneration,
        GubbTestKey key, CancellationToken token) =>
        StartActionAsync(new GubbTestStep($"private ComboBox popup key {key}", clean(id)),
            (attempt, deadline) => PressComboBoxPopupKeyCoreAsync(id, ownerIdentity, ownerAttachment, popupGeneration, key, null, attempt, deadline), token);

    internal Task PressDataGridChoicePopupKeyAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestKey key, CancellationToken token)
    {
        ValidateDataGridCellLocator(id, cell);
        TestingDataGridActionTarget target = new(cell.GridIdentity, cell.GridAttachment, cell.RowGeneration,
            cell.RowIdentity, cell.Column, cell.Header);
        return StartActionAsync(new GubbTestStep($"DataGrid choice popup key {key}", clean(id)), async (attempt, deadline) =>
        {
            TestingRequest request = new(id)
            {
                DataGridProtocol = TestingProtocol.DataGridProtocolName,
                DataGridActionTarget = target,
                ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1
            };
            TestingObservation observation;
            while (true)
            {
                observation = await ObserveAsync(request, attempt, deadline, allowUnsupported: true,
                    allowStale: true, recordText: false).ConfigureAwait(false);
                if (observation.Status != "not-ready") break;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
            if (observation is not { Status: "ok", Window: not null,
                    DataGridProtocol: TestingProtocol.DataGridProtocolName,
                    ComboBoxPopupProtocol: TestingProtocol.ComboBoxPopupV1,
                    ComboBoxPopup: { OwnerIdentity: > 0, OwnerAttachment: > 0, PopupGeneration: > 0 } popup } ||
                observation.DataGrid is not { DraftCell: { } draft } grid ||
                draft.Row != cell.Row || draft.RowIdentity != cell.RowIdentity || draft.Column != cell.Column ||
                grid.GridIdentity != cell.GridIdentity || grid.GridAttachment != cell.GridAttachment ||
                grid.RowGeneration != cell.RowGeneration ||
                !IsCurrentDataGridChoicePopup(observation, cell, requireKeyAdmission: false))
                throw new InvalidOperationException("The exact selected DataGrid choice draft does not own a current open popup; no key was sent.");

            await PressComboBoxPopupKeyCoreAsync(id, popup.OwnerIdentity, popup.OwnerAttachment,
                popup.PopupGeneration, key, cell, attempt, deadline).ConfigureAwait(false);
        }, token);
    }

    internal Task OpenDataGridChoicePopupAsync(string id, GubbTestDataGridCellLocator cell, CancellationToken token)
    {
        ValidateDataGridCellLocator(id, cell);
        return StartActionAsync(new GubbTestStep("open exact DataGrid choice popup", clean(id)),
            (attempt, deadline) => OpenDataGridChoicePopupCoreAsync(id, cell, attempt, deadline), token);
    }

    protected static bool IsCurrentDataGridChoiceEditor(TestingObservation observation,
        GubbTestDataGridCellLocator cell) => IsCurrentDataGridChoiceCell(observation, cell, requireEditorFocus: true);

    private static bool IsCurrentDataGridChoiceCell(TestingObservation observation,
        GubbTestDataGridCellLocator cell, bool requireEditorFocus) => observation is
        { Status: "ok", Window: not null, DataGridProtocol: TestingProtocol.DataGridProtocolName,
            DataGrid: { GridIdentity: var identity, GridAttachment: var attachment, RowGeneration: var generation,
                DraftCell: { } draft, DraftEditorFocused: var editorFocused, Cells: { Count: 1 } cells } } &&
        identity == cell.GridIdentity && attachment == cell.GridAttachment && generation == cell.RowGeneration &&
        draft.Row == cell.Row && draft.RowIdentity == cell.RowIdentity && draft.Column == cell.Column &&
        (!requireEditorFocus || editorFocused) &&
        cells[0] is { EditorKind: "DropDownList" } target && target.RowIdentity == cell.RowIdentity &&
        target.Column == cell.Column;

    protected static bool IsCurrentDataGridChoicePopup(TestingObservation observation,
        GubbTestDataGridCellLocator cell, bool requireKeyAdmission) =>
        IsCurrentDataGridChoiceCell(observation, cell, requireEditorFocus: false) && observation is
        { ComboBoxPopupProtocol: TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopup: { OwnerIdentity: var owner, OwnerAttachment: var ownerAttachment,
                PopupGeneration: > 0, Action: var action },
            DataGrid: { Cells: { Count: 1 } cells } } &&
        owner == cell.GridIdentity && ownerAttachment > 0 &&
        cells[0].Geometry?.ElementAttachment == ownerAttachment &&
        (!requireKeyAdmission || action is { Admitted: true });

    internal Task<GubbTestTarget> GetComboBoxEditorTargetAsync(string ownerId, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("resolve ComboBox editor", clean(ownerId)), async (attempt, deadline) =>
        {
            TestingRequest request = new()
            {
                ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
                ComboBoxEditorOwnerId = ownerId
            };
            TestingObservation observation;
            while (true)
            {
                observation = await ObserveAsync(request, attempt, deadline,
                    allowUnsupported: true, recordText: false).ConfigureAwait(false);
                if (observation.ComboBoxEditorProtocol != TestingProtocol.ComboBoxEditorProtocolName)
                    throw new NotSupportedException("The application host does not support exact ComboBox editor targets.");
                if (observation.Status != "not-ready") break;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }

            if (observation.Status != "ok" || observation.Window is not { } window ||
                observation.Element is not { Kind: "TextBox", Enabled: true, Visible: true } editor ||
                observation.ExactTarget is not
                { ComboBoxOwner: { Identity: > 0, Attachment: > 0 } comboOwner } reference)
                throw new InvalidOperationException($"The current editable ComboBox editor could not be resolved: {clean(observation.Status)}. " +
                    (CleanNullable(observation.Detail) ?? "The host did not return a current owner/editor reference."));
            if (observation.ExactTargetProtocol != TestingProtocol.ExactTargetProtocolName ||
                reference.WindowId != window.Id || reference.Scope != TestingProtocol.LiveInspectionWindowScopeName ||
                reference.RootIdentity <= 0 || reference.RootAttachment <= 0 || reference.Identity <= 0 ||
                reference.Attachment <= 0 || reference.ParentIdentity != comboOwner.Identity ||
                reference.Marker is not null)
                throw new InvalidDataException("The host returned an invalid exact ComboBox editor reference.");
            if (observation.ComboBoxEditorOwnerId != ownerId)
                throw new InvalidDataException("The host resolved a different ComboBox owner ID.");

            return new GubbTestTarget(GubbTestExactTarget.FromComboBox(this, editor.Id, reference));
        }, token);

    internal Task ClickComboBoxDisclosureAsync(string id, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("private ComboBox disclosure click", clean(id)),
            (attempt, deadline) => ClickComboBoxDisclosureCoreAsync(id, attempt, deadline), token);

    internal Task<GubbTestComboBoxPopupActionResult> ClickComboBoxPopupRowAsync(GubbTestComboBoxPopupRow row,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("private ComboBox popup row click", clean(row.Id)), async (attempt, deadline) =>
        {
            GubbTestComboBoxPopupActionResult result = await ClickComboBoxPopupRowCoreAsync(row, attempt, deadline).ConfigureAwait(false);
            Update(attempt, step => step with { Status = clean(result.Status) });
            return result;
        }, token);

    internal Task<GubbTestComboBoxActionResult> RefuseComboBoxScopeAsync(string id, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("ComboBox popup locator scope check", clean(id)), (attempt, _) =>
        {
            var result = new GubbTestComboBoxActionResult(false, "refused-owner-scope",
                Detail: "The option locator belongs to a different ComboBox tester scope.");
            Update(attempt, step => step with { Status = result.Status, Phase = "refused before native input" });
            return Task.FromResult(result);
        }, token);

    protected virtual Task MiddleClickTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private TextEditor middle-click script is available only on Win32.");

    protected virtual Task MovePointerWithinTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private TextEditor pointer-move script is available only on Win32.");

    protected virtual Task MovePointerToCoreAsync(string id, TimeSpan duration, ActionAttempt attempt,
        CancellationToken token) =>
        Task.FromException(new NotSupportedException("Visible pointer movement is available only on Win32."));

    protected virtual Task DoubleClickTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("TextEditor double-click input is available only on Win32.");

    protected virtual Task DragTextEditorSelectionCoreAsync(string id, double startX, double startY, double endX, double endY,
        bool editorRelative, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("TextEditor selection-drag input is available only on Win32.");

    protected virtual Task ClickTextEditorScrollTrackCoreAsync(string id, GubbTestScrollOrientation orientation,
        double x, double y, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private TextEditor scrollbar input case is available only on Win32.");

    protected virtual Task DragTextEditorScrollThumbCoreAsync(string id, GubbTestScrollOrientation orientation,
        double startX, double startY, double endX, double endY, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private TextEditor scrollbar input case is available only on Win32.");

    protected virtual Task PressComboBoxPopupKeyCoreAsync(string id, long ownerIdentity, long ownerAttachment, long popupGeneration,
        GubbTestKey key, GubbTestDataGridCellLocator? gridCell, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private ComboBox popup input case is available only on Win32.");

    protected virtual Task OpenDataGridChoicePopupCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Authenticated DataGrid choice popup opening is not supported by this test session.");

    protected virtual Task ClickComboBoxDisclosureCoreAsync(string id, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private ComboBox disclosure case is available only on Win32.");

    protected virtual Task<GubbTestComboBoxPopupActionResult> ClickComboBoxPopupRowCoreAsync(
        GubbTestComboBoxPopupRow row, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("The private ComboBox popup input case is available only on Win32.");

    protected virtual Task ClickCalendarDateCoreAsync(GubbTestCalendarDateLocator locator,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Calendar date input is currently supported only by the Win32 test driver.");

    protected virtual Task PressCalendarDatePopupKeyCoreAsync(GubbTestCalendarDateLocator locator, GubbTestKey key,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("DatePicker popup key input is currently supported only by the Win32 test driver.");

    internal Task<GubbTestTextState> ReadTextStateAsync(string id, string? dialogToken, CancellationToken token) =>
        ReadTextStateAsync(id, dialogToken, null, null, token);

    internal Task<GubbTestTextState> ReadTextStateAsync(string id, string? dialogToken, string? dialogPart,
        string? dialogLabel, CancellationToken token) =>
        ReadTextStateAsync(id, dialogToken, dialogPart, dialogLabel, null, token);

    internal Task<GubbTestTextState> ReadTextStateAsync(string id, string? dialogToken, string? dialogPart,
        string? dialogLabel, long? anchoredPopupRootIdentity, CancellationToken token) =>
        ReadTextStateAsync(id, dialogToken, dialogPart, dialogLabel, anchoredPopupRootIdentity, token, null);

    private Task<GubbTestTextState> ReadTextStateAsync(string? id, string? dialogToken, string? dialogPart,
        string? dialogLabel, long? anchoredPopupRootIdentity, CancellationToken token,
        GubbTestExactTarget? exactTarget, TestingOwnedWindowScope? ownedWindowScope = null) =>
        StartValueActionAsync(new GubbTestStep("read text state", id is null ? null : clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe text state" });
            while (true)
            {
                TestingRequest request = (exactTarget is null
                    ? ElementRequest(id!, dialogPart, dialogLabel)
                    : new TestingRequest(id)) with
                {
                    TextStateProtocol = TestingProtocol.TextStateProtocolName
                };
                TestingObservation observation = exactTarget is null
                    ? await ObserveAsync(request, attempt, deadline, allowUnsupported: true,
                        recordText: false, dialogToken: dialogToken).ConfigureAwait(false)
                    : await ObserveTargetAsync(request, attempt, deadline,
                        allowUnsupported: true, recordText: false,
                        allowComboBoxEditorKeyboard: exactTarget.Reference.ComboBoxOwner is not null).ConfigureAwait(false);
                if (observation.Status == "missing")
                    throw new InvalidOperationException(id is null
                        ? "The inspected target is no longer live."
                        : $"No live control has ID '{clean(id)}'.");
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.TextStateProtocol != TestingProtocol.TextStateProtocolName)
                    throw new NotSupportedException("The application host does not support text-state observation protocol 'gubb-text-state-v1'.");
                if (observation.Status == "unsupported")
                    throw new NotSupportedException(clean(observation.Detail ?? "The current control does not support text-state observation."));
                if (observation.Status != "ok" || observation.TextState is not { } state)
                    throw new InvalidDataException("The host accepted text-state observation without returning a text-state snapshot.");
                if (dialogPart is not null)
                    _ = CheckPartIdentity(dialogPart, null, observation.Element ??
                        throw new InvalidDataException("The host omitted the generated dialog part."));
                return ToPublicTextState(state);
            }
        }, token, anchoredPopupRootIdentity, exactTarget, ownedWindowScope);

    internal Task<GubbTestTabState> ReadTabStateAsync(string id, CancellationToken token) => ReadTabStateAsync(id, null, token);

    internal Task<GubbTestDataGridState> ReadDataGridStateAsync(string id,
        IReadOnlyList<GubbTestDataGridCellAddress>? cells, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (cells is { Count: > TestingProtocol.MaximumDataGridCells })
            throw new ArgumentOutOfRangeException(nameof(cells), "DataGrid observation is limited to 16 requested cells.");
        TestingDataGridCellRequest[] requests = cells?.Select(cell =>
        {
            ArgumentNullException.ThrowIfNull(cell);
            if (cell.Row < 0 || cell.Column < 0) throw new ArgumentOutOfRangeException(nameof(cells));
            return new TestingDataGridCellRequest(cell.Row, cell.Column);
        }).ToArray() ?? [];
        return StartValueActionAsync(new GubbTestStep("read DataGrid state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe DataGrid state" });
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest(id)
                {
                    DataGridProtocol = TestingProtocol.DataGridProtocolName,
                    DataGridCells = requests.Length == 0 ? null : requests
                }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowOverflow: true,
                    recordText: false).ConfigureAwait(false);
                if (observation.DataGridProtocol != TestingProtocol.DataGridProtocolName)
                    throw new NotSupportedException("The application host does not support DataGrid protocol 'gubb-data-grid-v1'.");
                if (observation.Status == "missing") throw new InvalidOperationException($"No live control has ID '{clean(id)}'.");
                if (observation.Status == "ambiguous") throw new InvalidOperationException(clean(observation.Detail ?? $"Control ID '{clean(id)}' is duplicated."));
                if (observation.Status == "not-ready") { await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false); continue; }
                if (observation.Status == "unsupported") throw new NotSupportedException(clean(observation.Detail ?? "The current control does not support DataGrid observation."));
                if (observation.Status == "overflow") throw new InvalidOperationException(clean(observation.Detail ?? "The DataGrid state exceeds its observation limits."));
                if (observation.Status != "ok" || observation.DataGrid is not { } state)
                    throw new InvalidDataException("The host accepted DataGrid observation without returning DataGrid state.");
                if (observation.Window is not { } window)
                    throw new InvalidDataException("The host returned DataGrid state without its owning window.");
                return ToPublicDataGridState(id, window.Id, state);
            }
        }, token);
    }

    private async Task<TestingObservation> ObserveListBoxRequestAsync(TestingRequest request,
        ActionAttempt attempt, CancellationToken deadline, bool allowUnsupported, bool allowAmbiguous,
        bool allowStale = false)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(request, attempt, deadline,
                allowUnsupported: allowUnsupported, allowAmbiguous: allowAmbiguous, allowStale: allowStale,
                recordText: false).ConfigureAwait(false);
            if (observation.Status != "not-ready") return observation;
            await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
        }
    }

    internal Task<GubbTestListBoxState> ReadListBoxStateAsync(string id, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read ListBox state", clean(id)), async (attempt, deadline) =>
        {
            TestingObservation observation = await ObserveListBoxRequestAsync(new TestingRequest(id)
            {
                ListBoxProtocol = TestingProtocol.ListBoxProtocolName
            }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true).ConfigureAwait(false);
            if (observation.ListBoxProtocol != TestingProtocol.ListBoxProtocolName)
                throw new NotSupportedException("The application host does not support ListBox row protocol 'gubb-listbox-rows-v1'.");
            if (observation.Status == "ambiguous") throw new InvalidOperationException(clean(observation.Detail ?? "The ListBox ID is ambiguous."));
            if (observation.Status == "missing") throw new InvalidOperationException($"No live element has ID '{clean(id)}'.");
            if (observation.Status == "unsupported") throw new NotSupportedException(clean(observation.Detail ?? "The element is not a ListBox."));
            if (observation.Status != "ok" || observation.ListBox is not { } state)
                throw new InvalidDataException("The host omitted the ListBox state.");
            return new GubbTestListBoxState(state.ListIdentity, state.ListAttachment, state.Count,
                Array.AsReadOnly(state.SelectedIndexes.ToArray()));
        }, token);

    internal Task<GubbTestListBoxRowLocator> ReadListBoxRowAsync(string id, int index, string labelId,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("locate ListBox occurrence", clean(id)), async (attempt, deadline) =>
        {
            TestingObservation observation = await ObserveListBoxRequestAsync(new TestingRequest(id)
            {
                ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
                ListBoxTarget = new TestingListBoxTarget(index, 0, labelId)
            }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowStale: true).ConfigureAwait(false);
            if (observation.ListBoxProtocol != TestingProtocol.ListBoxProtocolName)
                throw new NotSupportedException("The application host does not support ListBox row protocol 'gubb-listbox-rows-v1'.");
            if (observation.Status is "missing" or "ambiguous" or "unsupported" or "stale")
                throw new InvalidOperationException(clean(observation.Detail ?? $"ListBox occurrence lookup returned '{observation.Status}'."));
            if (observation.Status != "ok" || observation.Window is not { } window ||
                observation.ListBox is not { Row: { } row, Admitted: true } state ||
                row.HitX is not double hitX || row.HitY is not double hitY)
                throw new InvalidOperationException(clean(observation.ListBox?.Detail ?? observation.Detail ??
                    "The exact ListBox Label does not have a visible admitted hit."));
            if (window.Host != "Win32" || window.Handle <= 0)
                throw new NotSupportedException("Exact ListBox row clicks currently require the guarded Win32 input route.");
            return new GubbTestListBoxRowLocator(id, _dataGridSessionIdentity, window.Id,
                state.ListIdentity, state.ListAttachment, row.Index, row.Identity, labelId, hitX, hitY);
        }, token);

    internal Task<GubbTestListBoxRow> ReadListBoxRowStateAsync(string id, int index, string? labelId,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read ListBox occurrence", clean(id)), async (attempt, deadline) =>
        {
            TestingObservation observation = await ObserveListBoxRequestAsync(new TestingRequest(id)
            {
                ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
                ListBoxTarget = new TestingListBoxTarget(index, 0, labelId)
            }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowStale: true).ConfigureAwait(false);
            if (observation.ListBoxProtocol != TestingProtocol.ListBoxProtocolName)
                throw new NotSupportedException("The application host does not support ListBox row protocol 'gubb-listbox-rows-v1'.");
            if (observation.Status != "ok" || observation.ListBox?.Row is not { } row)
                throw new InvalidOperationException(clean(observation.Detail ?? $"ListBox occurrence lookup returned '{observation.Status}'."));
            return new GubbTestListBoxRow(row.Index, row.Identity, row.Selected, row.Checked,
                row.Focused, row.Visible, row.LabelText, row.Left, row.Top, row.Width, row.Height, row.HitX, row.HitY);
        }, token);

    internal Task<GubbTestScopedLabelState?> ReadScopedLabelAsync(string scopeHostId, string labelId,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read scoped card Label", clean(scopeHostId)), async (attempt, deadline) =>
        {
            TestingObservation observation = await ObserveListBoxRequestAsync(new TestingRequest(scopeHostId)
            {
                ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
                ScopedLabelId = labelId
            }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true).ConfigureAwait(false);
            if (observation.ListBoxProtocol != TestingProtocol.ListBoxProtocolName)
                throw new NotSupportedException("The application host does not support scoped card Label observations.");
            if (observation.Status == "missing") return null;
            if (observation.Status != "ok" || observation.ScopedLabel is not { } state)
                throw new InvalidOperationException(clean(observation.Detail ?? $"Scoped Label lookup returned '{observation.Status}'."));
            return new GubbTestScopedLabelState(state.Identity, state.Visible, state.Focused, state.Text,
                state.Left, state.Top, state.Width, state.Height);
        }, token);

    internal Task ClickListBoxRowAsync(string id, GubbTestListBoxRowLocator locator, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (locator.ListId != id || locator.SessionIdentity != _dataGridSessionIdentity ||
            string.IsNullOrEmpty(locator.WindowId) || locator.ListIdentity <= 0 || locator.ListAttachment <= 0 ||
            locator.Index < 0 || locator.RowIdentity <= 0 || string.IsNullOrEmpty(locator.LabelId) ||
            !double.IsFinite(locator.HitX) || !double.IsFinite(locator.HitY))
            throw new ArgumentException("The ListBox row locator is malformed or belongs to another tester session.", nameof(locator));
        return StartActionAsync(new GubbTestStep("click exact ListBox occurrence", clean(id)),
            (attempt, deadline) => ClickListBoxRowCoreAsync(locator, attempt, deadline), token);
    }

    internal Task<GubbTestDataGridCellLocator> FindUniqueDataGridCellAsync(string id, string keyHeader,
        string exactValue, string destinationHeader, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ValidateDataGridLookupText(keyHeader, nameof(keyHeader));
        ValidateDataGridLookupText(exactValue, nameof(exactValue));
        ValidateDataGridLookupText(destinationHeader, nameof(destinationHeader));
        return StartValueActionAsync(new GubbTestStep("locate unique DataGrid cell", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "resolve exact DataGrid row value" });
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                DataGridProtocol = TestingProtocol.DataGridProtocolName,
                DataGridLookup = new TestingDataGridLookup(keyHeader, exactValue, destinationHeader)
            }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowOverflow: true,
                recordText: false).ConfigureAwait(false);
            if (observation.DataGridProtocol != TestingProtocol.DataGridProtocolName)
                throw new NotSupportedException("The application host does not support DataGrid protocol 'gubb-data-grid-v1'.");
            if (observation.Status == "missing") throw new InvalidOperationException($"No live control has ID '{clean(id)}'.");
            if (observation.Status == "ambiguous") throw new InvalidOperationException(clean(observation.Detail ?? $"Control ID '{clean(id)}' is duplicated."));
            if (observation.Status == "not-ready") throw new InvalidOperationException("The DataGrid has no completed layout yet.");
            if (observation.Status == "unsupported") throw new NotSupportedException(clean(observation.Detail ?? "The identified element is not a DataGrid."));
            if (observation.Status == "overflow") throw new InvalidOperationException(clean(observation.Detail ?? "The DataGrid lookup exceeds its scan limit."));
            if (observation.Status != "ok" || observation.DataGrid is not { } state || state.Lookup is not { } lookup)
                throw new InvalidDataException("The host omitted the exact DataGrid lookup result.");
            if (lookup.Status == "missing") throw new InvalidOperationException("No committed row matches the exact key value, or a named header is missing.");
            if (lookup.Status == "ambiguous") throw new InvalidOperationException("The key value or named header is not unique.");
            if (lookup is not { Status: "ok", Row: { } row, RowIdentity: { } rowIdentity, Column: { } column, Header: { } header })
                throw new InvalidDataException("The DataGrid lookup returned an invalid locator.");
            if (observation.Window is not { } window)
                throw new InvalidDataException("The host returned a DataGrid lookup without its owning window.");
            return ToLocator(id, window.Id, row, rowIdentity, column, header,
                state.GridIdentity, state.GridAttachment, state.RowGeneration);
        }, token);
    }

    internal async Task<GubbTestDataGridCellLocator> ResolveDataGridCellAsync(string id, int row,
        string exactHeader, CancellationToken token)
    {
        GubbTestDataGridState state = await ReadDataGridStateAsync(id, null, token).ConfigureAwait(false);
        int[] columns = state.Headers.Where(header => string.Equals(header.Header, exactHeader, StringComparison.Ordinal))
            .Select(header => header.Index).ToArray();
        if (columns.Length == 0) throw new InvalidOperationException("No DataGrid column has the exact requested header.");
        if (columns.Length > 1) throw new InvalidOperationException("The exact DataGrid header is ambiguous.");
        if ((uint)row >= (uint)state.RowCount) throw new ArgumentOutOfRangeException(nameof(row));
        GubbTestDataGridState observed = await ReadDataGridStateAsync(id, [new GubbTestDataGridCellAddress(row, columns[0])], token).ConfigureAwait(false);
        if (state.SessionIdentity != observed.SessionIdentity || state.WindowId != observed.WindowId ||
            state.GridIdentity != observed.GridIdentity || state.GridAttachment != observed.GridAttachment ||
            state.RowGeneration != observed.RowGeneration)
            throw new InvalidOperationException("The DataGrid was replaced while resolving its cell; no locator was returned.");
        GubbTestDataGridCell cell = observed.Cells.Single(candidate => candidate.Row == row && candidate.Column == columns[0]);
        return new GubbTestDataGridCellLocator(id, observed.SessionIdentity, observed.WindowId, observed.GridIdentity,
            observed.GridAttachment, observed.RowGeneration, cell.RowIdentity, row, columns[0], cell.Header);
    }

    internal async Task<GubbTestDataGridCellLocator> ResolveDataGridCellAsync(string id, int row, int column,
        CancellationToken token)
    {
        GubbTestDataGridState state = await ReadDataGridStateAsync(id,
            [new GubbTestDataGridCellAddress(row, column)], token).ConfigureAwait(false);
        if ((uint)row >= (uint)state.RowCount) throw new ArgumentOutOfRangeException(nameof(row));
        if ((uint)column >= (uint)state.Headers.Count) throw new ArgumentOutOfRangeException(nameof(column));
        GubbTestDataGridCell cell = state.Cells.Single(candidate => candidate.Row == row && candidate.Column == column);
        return new GubbTestDataGridCellLocator(id, state.SessionIdentity, state.WindowId, state.GridIdentity,
            state.GridAttachment, state.RowGeneration, cell.RowIdentity, row, column, cell.Header);
    }

    internal Task ClickDataGridCellAsync(string id, GubbTestDataGridCellLocator cell, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ValidateDataGridCellLocator(id, cell);
        return StartActionAsync(new GubbTestStep("click DataGrid cell", clean(id)),
            (attempt, deadline) => ClickAsync(id, null, null, null, attempt, deadline, dataGridCell: cell), token);
    }

    internal Task<GubbTestTreeViewLeafLocator> ReadTreeViewLeafLocatorAsync(string id,
        IReadOnlyList<string> exactPath, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(exactPath);
        IReadOnlyList<string> path = Array.AsReadOnly(exactPath.ToArray());
        if (path.Count is < 1 or > 16 || path.Any(segment => string.IsNullOrEmpty(segment) || segment.Length > 512 || segment.IndexOf('\0') >= 0))
            throw new ArgumentException("A TreeView leaf locator requires 1 to 16 exact, non-empty labels of at most 512 characters.", nameof(exactPath));
        return StartValueActionAsync(new GubbTestStep("read exact TreeView leaf locator", clean(id)), async (attempt, deadline) =>
        {
            var request = new TestingRequest(id)
            {
                TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName,
                TreeViewActionTarget = new TestingTreeViewActionTarget(0, 0, 0, path, 0, 0, null, null, null)
            };
            TestingObservation observation;
            while (true)
            {
                observation = await ObserveAsync(request, attempt, deadline, allowUnsupported: true,
                    allowAmbiguous: true, recordText: false).ConfigureAwait(false);
                if (!IsLayoutWait(observation))
                    break;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
            if (observation.TreeViewActionProtocol != TestingProtocol.TreeViewActionProtocolName)
                throw new NotSupportedException("The application host does not support exact TreeView row protocol 'gubb-tree-row-actions-v1'.");
            if (observation.Status != "ok" || observation.Window is not { } window || !HasSupportedTreeWindow(window) ||
                observation.TreeViewAction is not { Admitted: true, Geometry: { } geometry } action)
            {
                string detail = observation.TreeViewAction?.Detail ?? observation.Detail ?? "The exact TreeView leaf is unavailable.";
                throw new InvalidOperationException($"{detail} No native input was sent.");
            }
            return new GubbTestTreeViewLeafLocator(id, _dataGridSessionIdentity, window.Id, path,
                action.TreeIdentity, action.TreeAttachment, action.Revision, action.CaptionIdentity,
                action.CaptionAttachment, geometry, window);
        }, token);
    }

    internal Task ClickTreeViewLeafAsync(string id, GubbTestTreeViewLeafLocator locator, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!string.Equals(id, locator.Id, StringComparison.Ordinal))
            throw new ArgumentException("The TreeView locator belongs to a different element ID.", nameof(locator));
        if (locator.SessionIdentity != _dataGridSessionIdentity || string.IsNullOrEmpty(locator.WindowId) ||
            locator.Window.Id != locator.WindowId || !HasSupportedTreeWindow(locator.Window) || locator.TreeIdentity <= 0 ||
            locator.TreeAttachment <= 0 || locator.Revision < 0 || locator.CaptionIdentity <= 0 ||
            locator.CaptionAttachment <= 0 || locator.Path.Count is < 1 or > 16 ||
            locator.Path.Any(segment => string.IsNullOrEmpty(segment) || segment.Length > 512 || segment.IndexOf('\0') >= 0))
            throw new ArgumentException("The TreeView leaf locator is malformed or belongs to another tester session.", nameof(locator));
        return StartActionAsync(new GubbTestStep("click exact TreeView leaf", clean(id)),
            (attempt, deadline) => ClickTreeViewLeafCoreAsync(locator, attempt, deadline), token);
    }

    private static bool HasSupportedTreeWindow(TestingWindow window)
    {
        if (window.Host == "Win32") return window.Handle > 0;
        return window.Host == "Wayland" && window.Handle == 0;
    }

    internal Task TypeLatinKeysDataGridAsync(string id, GubbTestDataGridCellLocator cell, string text,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(text);
        ValidateDataGridCellLocator(id, cell);
        if (text.Length is < 1 or > 32 || text.Any(character => character is not (>= 'a' and <= 'z') and not ' '))
            throw new ArgumentOutOfRangeException(nameof(text), "Latin key input accepts 1 to 32 lowercase ASCII letters or spaces.");
        return StartActionAsync(new GubbTestStep("type Latin keys in DataGrid cell", clean(id)),
            (attempt, deadline) => TypeLatinKeysDataGridCoreAsync(id, cell, text, attempt, deadline), token);
    }

    private void ValidateDataGridCellLocator(string id, GubbTestDataGridCellLocator cell)
    {
        if (cell.GridId != id) throw new ArgumentException("The DataGrid cell locator belongs to a different element ID.", nameof(cell));
        if (cell.SessionIdentity != _dataGridSessionIdentity || string.IsNullOrEmpty(cell.WindowId) ||
            cell.GridIdentity <= 0 || cell.GridAttachment <= 0 || cell.RowGeneration < 0 || cell.RowIdentity <= 0 ||
            cell.Row < 0 || cell.Column < 0 || cell.Header is null)
            throw new ArgumentException("The DataGrid cell locator is malformed.", nameof(cell));
    }

    internal Task WheelDataGridCellAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestDataGridWheelAxis axis, int detents, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ValidateDataGridCellLocator(id, cell);
        if (axis is not (GubbTestDataGridWheelAxis.Vertical or GubbTestDataGridWheelAxis.Horizontal))
            throw new ArgumentOutOfRangeException(nameof(axis));
        if (detents is < -8 or > 8 || detents == 0) throw new ArgumentOutOfRangeException(nameof(detents), "Wheel detents must be between -8 and -1 or 1 and 8.");
        return StartActionAsync(new GubbTestStep($"{axis.ToString().ToLowerInvariant()} wheel DataGrid cell", clean(id))
        {
            WheelAxis = axis.ToString(),
            WheelDetents = detents
        },
            (attempt, deadline) => WheelDataGridCellCoreAsync(id, cell, axis, detents, attempt, deadline), token);
    }

    internal Task WheelFilePickerRowAsync(string id, string dialogToken, string exactLabel, int detents,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(dialogToken);
        ArgumentException.ThrowIfNullOrEmpty(exactLabel);
        if (detents is < -8 or > 8 || detents == 0)
            throw new ArgumentOutOfRangeException(nameof(detents), "Wheel detents must be between -8 and -1 or 1 and 8.");
        return StartActionAsync(new GubbTestStep("file picker wheel", clean(id))
        {
            WheelAxis = GubbTestWheelAxis.Vertical.ToString(),
            WheelDetents = detents
        },
            (attempt, deadline) => WheelFilePickerRowCoreAsync(id, dialogToken, exactLabel, detents, attempt, deadline), token);
    }

    internal Task DoubleClickDataGridCellAsync(string id, GubbTestDataGridCellLocator cell, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ValidateDataGridCellLocator(id, cell);
        return StartActionAsync(new GubbTestStep("double-click DataGrid cell", clean(id)),
            (attempt, deadline) => DoubleClickDataGridCellCoreAsync(id, cell, attempt, deadline), token);
    }

    private static void ValidateDataGridLookupText(string value, string parameter)
    {
        if (value.Length > TestingProtocol.MaximumDataGridTextLength || value.IndexOf('\0') >= 0)
            throw new ArgumentOutOfRangeException(parameter, "DataGrid locator values are limited to 4096 UTF-16 units and cannot contain NUL.");
    }

    protected static GubbTestDataGridCell RequireEditableDataGridDraft(GubbTestDataGridState state,
        GubbTestDataGridCellLocator target)
    {
        GubbTestDataGridCell? cell = state.Cells.SingleOrDefault(candidate =>
            candidate.Row == target.Row && candidate.Column == target.Column && candidate.RowIdentity == target.RowIdentity);
        if (!state.Enabled || !state.Visible || state.DraftCell != target || state.DraftText is null ||
            !state.DraftEditorFocused || state.DraftParked || cell is not
                { Enabled: true, Visible: true, Focused: true, ReadOnly: false, RowEnabled: true, ColumnEnabled: true } ||
            cell.Geometry is not { Width: > 0, Height: > 0, ClipWidth: > 0, ClipHeight: > 0 })
            throw new InvalidOperationException("Latin key input requires the exact visible, enabled, focused editable DataGrid draft.");
        return cell;
    }

    private GubbTestDataGridCellLocator ToLocator(string id, string windowId, int row,
        long rowIdentity, int column, string header, long gridIdentity, long gridAttachment, long rowGeneration) =>
        new(id, _dataGridSessionIdentity, windowId, gridIdentity, gridAttachment, rowGeneration,
            rowIdentity, row, column, header);

    protected static bool SameDataGridAction(TestingDataGridActionAdmission expected,
        TestingDataGridActionAdmission actual)
    {
        TestingDataGridGeometry? a = expected.Geometry, b = actual.Geometry;
        return expected.Status == "ok" && actual.Status == "ok" && expected.Admitted && actual.Admitted &&
            expected.GridIdentity == actual.GridIdentity && expected.GridAttachment == actual.GridAttachment &&
            expected.RowGeneration == actual.RowGeneration && expected.RowIdentity == actual.RowIdentity &&
            expected.Row == actual.Row && expected.Column == actual.Column && expected.Header == actual.Header &&
            expected.ContentRevision == actual.ContentRevision && expected.LayoutRevision == actual.LayoutRevision &&
            expected.EditorAttachment == actual.EditorAttachment && a is not null && b is not null &&
            a.Left == b.Left && a.Top == b.Top && a.Width == b.Width && a.Height == b.Height &&
            a.ClipLeft == b.ClipLeft && a.ClipTop == b.ClipTop && a.ClipWidth == b.ClipWidth &&
            a.ClipHeight == b.ClipHeight;
    }

    protected static bool SameDataGridWindow(TestingWindow first, TestingWindow second) =>
        first.Id == second.Id && first.Handle == second.Handle && first.Host == second.Host &&
        first.Renderer == second.Renderer && first.Frame == second.Frame && first.Revision == second.Revision &&
        first.Scale == second.Scale && first.ContentX == second.ContentX && first.ContentY == second.ContentY &&
        first.ContentWidth == second.ContentWidth && first.ContentHeight == second.ContentHeight &&
        first.PixelWidth == second.PixelWidth && first.PixelHeight == second.PixelHeight;

    internal Task<GubbTestTabState> ReadTabStateAsync(string id, string? dialogToken, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read tab state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe TabView state" });
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest(id)
                {
                    TabStateProtocol = TestingProtocol.TabStateProtocolName
                }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowOverflow: true,
                    recordText: false, dialogToken: dialogToken).ConfigureAwait(false);
                if (observation.TabStateProtocol != TestingProtocol.TabStateProtocolName)
                    throw new NotSupportedException("The application host does not support TabView observation protocol 'gubb-tab-state-v1'.");
                if (observation.Status == "missing")
                    throw new InvalidOperationException($"No live control has ID '{clean(id)}'.");
                if (observation.Status == "ambiguous")
                    throw new InvalidOperationException(clean(observation.Detail ?? $"Control ID '{clean(id)}' is duplicated."));
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status == "unsupported")
                    throw new NotSupportedException(clean(observation.Detail ?? "The current control does not support TabView observation."));
                if (observation.Status == "overflow")
                    throw new InvalidOperationException(clean(observation.Detail ?? "The TabView state exceeds the observation limits."));
                if (observation.Status != "ok" || observation.TabState is not { } state)
                    throw new InvalidDataException("The host accepted TabView observation without returning a TabView snapshot.");
                return ToPublicTabState(state);
            }
        }, token);

    internal Task<GubbTestControlState> ReadControlStateAsync(string id, string? dialogToken, CancellationToken token) =>
        ReadControlStateAsync(id, dialogToken, null, token);

    internal Task<GubbTestTextState> ReadTargetTextStateAsync(GubbTestTarget target, CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        return ReadTextStateAsync(exactTarget.Id, null, null, null, null, token, exactTarget);
    }

    internal Task ExpectTargetFocusedAsync(GubbTestTarget target, CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        string? id = exactTarget.Id;
        return StartActionAsync(new GubbTestStep("expect inspected target focus", id is null ? null : clean(id)),
            (attempt, deadline) => ExpectFocusedAsync(id, null, null, null, attempt, deadline),
            token, exactTarget: exactTarget);
    }

    internal Task<IReadOnlyList<GubbTestInspectionElement>> InspectAsync(GubbTestWindow window, string? rootId,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(window);
        const int maximumElements = 16_384;
        string scope = rootId is null ? "window" : "subtree";
        string locator = rootId ?? "window";
        return StartValueActionAsync(new GubbTestStep("inspect live window", clean(locator)), async (attempt, deadline) =>
        {
            var elements = new List<GubbTestInspectionElement>();
            var identities = new HashSet<long>();
            long? rootIdentity = null;
            long? rootAttachment = null;
            long? continuationIdentity = null;
            long? continuationAttachment = null;
            TestingWindow? originalWindow = null;
            GubbTestInspectionOrigin? origin = null;

            while (true)
            {
                Update(attempt, step => step with { Phase = "read live inspection page" });
                TestingObservation observation = await ObserveAsync(new TestingRequest
                {
                    LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
                    LiveInspection = new TestingLiveInspectionRequest(scope, rootIdentity, rootAttachment,
                        TargetId: rootIdentity.HasValue ? null : rootId,
                        ContinuationIdentity: continuationIdentity,
                        ContinuationAttachment: continuationAttachment)
                }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, allowOverflow: true,
                    allowStale: true, allowClosed: true, recordText: false).ConfigureAwait(false);

                if (observation.Status == "closed")
                    throw new InvalidOperationException("The application window is closed; live inspection is unavailable.");
                if (observation.LiveInspectionProtocol != TestingProtocol.LiveInspectionProtocolName)
                    throw new NotSupportedException($"Live inspection requires a host that supports '{TestingProtocol.LiveInspectionProtocolName}'.");
                if (observation.Status == "not-ready")
                {
                    if (observation.LiveInspection is not null || observation.Element is not null)
                        throw new InvalidDataException("The host returned live inspection records with a not-ready status.");
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status == "unsupported")
                    throw new NotSupportedException(CleanControlStateDetail(observation.Detail) ??
                        $"The host does not support '{TestingProtocol.LiveInspectionProtocolName}'.");
                if (observation.Status == "missing")
                    throw new InvalidOperationException($"Inspection root ID '{clean(rootId ?? string.Empty)}' is missing.");
                if (observation.Status == "ambiguous")
                    throw new InvalidOperationException(CleanControlStateDetail(observation.Detail) ??
                        $"Inspection root ID '{clean(rootId ?? string.Empty)}' is ambiguous.");
                if (observation.Status == "stale")
                    throw new InvalidOperationException(CleanControlStateDetail(observation.Detail) ??
                        "The live inspection root or continuation is stale.");
                if (observation.Status == "overflow")
                    throw new InvalidOperationException(CleanControlStateDetail(observation.Detail) ??
                        "The live inspection exceeded the host's bounded tree limit.");
                if (observation.Status != "ok" || observation.Window is not { } currentWindow ||
                    observation.Element is not null || observation.LiveInspection is not { } page)
                    throw new InvalidDataException("The host accepted live inspection without returning a bounded page.");

                if (originalWindow is null)
                {
                    originalWindow = currentWindow;
                    rootIdentity = page.RootIdentity;
                    rootAttachment = page.RootAttachment;
                    origin = new GubbTestInspectionOrigin(window, currentWindow.Id, scope,
                        page.RootIdentity, page.RootAttachment);
                }
                else if (currentWindow.Id != originalWindow.Id || currentWindow.Handle != originalWindow.Handle ||
                    page.RootIdentity != rootIdentity || page.RootAttachment != rootAttachment)
                {
                    throw new InvalidOperationException("The live inspection window or root changed before all pages were read.");
                }

                if (page.Scope != scope || page.RootIdentity <= 0 || page.RootAttachment <= 0 || page.Elements is null)
                    throw new InvalidDataException("The host returned an invalid live inspection page or scope.");
                if (page.Elements.Count == 0)
                    throw new InvalidOperationException("The live inspection continuation became stale before its next page was read.");
                GubbTestInspectionOrigin inspectionOrigin = origin ??
                    throw new InvalidDataException("The host returned a live inspection page without an inspection origin.");
                if (elements.Count == 0 && page.Elements[0].Identity != page.RootIdentity)
                    throw new InvalidDataException("The first live inspection page does not start with its exact root.");
                if (elements.Count == 0 && page.Elements[0].Attachment != page.RootAttachment)
                    throw new InvalidDataException("The first live inspection page does not start with its exact root attachment.");
                if (elements.Count == 0 && rootId is not null && page.Elements[0].Id != rootId)
                    throw new InvalidDataException("The first live inspection page does not match the exact requested subtree ID.");

                foreach (TestingLiveInspectionElement item in page.Elements)
                {
                    if (elements.Count >= maximumElements)
                        throw new InvalidDataException("The host returned more than 16,384 live inspection elements.");
                    if (item.Identity <= 0 || item.Attachment <= 0 || identities.Contains(item.Identity) ||
                        item.ParentIdentity is <= 0 || item.NearestInstanceIdentity is <= 0 ||
                        string.IsNullOrEmpty(item.Kind) || item.Kind.Length > 128)
                        throw new InvalidDataException("The host returned invalid or duplicate live inspection identity data.");
                    if (elements.Count > 0 && (item.ParentIdentity is not { } parentIdentity || !identities.Contains(parentIdentity)))
                        throw new InvalidDataException("The host returned a live inspection element without its observed parent.");

                    (GubbTestCaptionStatus captionStatus, string? caption) = ValidateLiveCaption(item.CaptionStatus, item.Caption);
                    GubbTestBounds? bounds = ProjectLiveInspectionBounds(item.LogicalBounds, "committed bounds");
                    GubbTestBounds? clippedBounds = ProjectLiveInspectionBounds(item.ClippedBounds, "clipped bounds");
                    if ((bounds is null) != (clippedBounds is null))
                        throw new InvalidDataException("The host returned incomplete live inspection geometry.");
                    ValidateLiveInspectionClip(bounds, clippedBounds);
                    if (captionStatus == GubbTestCaptionStatus.Hidden && item.Visible)
                        throw new InvalidDataException("The host returned a hidden caption status for a visible element.");
                    identities.Add(item.Identity);
                    elements.Add(new GubbTestInspectionElement(inspectionOrigin, item.Identity, item.Attachment,
                        item.ParentIdentity, item.NearestInstanceIdentity, item.AssociatedTargetIdentity,
                        item.AssociatedTargetAttachment, item.Id, item.Kind, item.Enabled, item.Visible,
                        item.Focused, caption, captionStatus, bounds, clippedBounds));
                }

                if (!page.HasMore)
                {
                    if (page.ContinuationIdentity is not null || page.ContinuationAttachment is not null)
                        throw new InvalidDataException("The final live inspection page unexpectedly included a continuation.");
                    return (IReadOnlyList<GubbTestInspectionElement>)Array.AsReadOnly(elements.ToArray());
                }

                if (page.ContinuationIdentity is not { } nextIdentity ||
                    page.ContinuationAttachment is not { } nextAttachment ||
                    nextIdentity <= 0 || nextAttachment <= 0 || page.Elements[^1].Identity != nextIdentity ||
                    page.Elements[^1].Attachment != nextAttachment ||
                    nextIdentity == continuationIdentity && nextAttachment == continuationAttachment)
                    throw new InvalidDataException("The live inspection page did not advance its continuation.");

                continuationIdentity = nextIdentity;
                continuationAttachment = nextAttachment;
            }
        }, token);
    }

    private static (GubbTestCaptionStatus Status, string? Caption) ValidateLiveCaption(string status, string? caption)
    {
        GubbTestCaptionStatus projected = status switch
        {
            "exact" => GubbTestCaptionStatus.Exact,
            "empty" => GubbTestCaptionStatus.Empty,
            "hidden" => GubbTestCaptionStatus.Hidden,
            "omitted" => GubbTestCaptionStatus.Omitted,
            "suppressed" => GubbTestCaptionStatus.Suppressed,
            "over-limit" => GubbTestCaptionStatus.OverLimit,
            _ => throw new InvalidDataException("The host returned an unknown live caption status.")
        };
        bool valid = projected switch
        {
            GubbTestCaptionStatus.Exact => caption is { Length: > 0 and <= TestingProtocol.MaximumTextStateLength },
            GubbTestCaptionStatus.Empty => caption == string.Empty,
            _ => caption is null
        };
        if (!valid) throw new InvalidDataException("The host returned caption text inconsistent with its live caption status.");
        return (projected, caption);
    }

    private static (GubbTestCaptionStatus? Status, string? Caption) ValidateDirectCaption(string? status,
        string? caption, bool visible)
    {
        if (status is null)
        {
            if (caption is not null)
                throw new InvalidDataException("The host returned a direct caption without caption status metadata.");
            return (null, null);
        }

        (GubbTestCaptionStatus projected, string? exactCaption) = ValidateLiveCaption(status, caption);
        if (projected == GubbTestCaptionStatus.Hidden && visible)
            throw new InvalidDataException("The host returned a hidden caption status for a visible control.");
        return (projected, exactCaption);
    }

    private static GubbTestBounds? ProjectLiveInspectionBounds(TestingBounds? bounds, string name)
    {
        if (bounds is not { } value) return null;
        return ValidateBounds(value, name);
    }

    private static void ValidateLiveInspectionClip(GubbTestBounds? bounds, GubbTestBounds? clippedBounds)
    {
        if (bounds is not { } placed || clippedBounds is not { } clipped) return;
        if ((clipped.Width > 0 && (clipped.Left < placed.Left || clipped.Left + clipped.Width > placed.Left + placed.Width)) ||
            (clipped.Height > 0 && (clipped.Top < placed.Top || clipped.Top + clipped.Height > placed.Top + placed.Height)))
            throw new InvalidDataException("The host returned clipped live inspection bounds outside the committed bounds.");
    }

    internal Task<GubbTestControlState> ReadControlStateAsync(string id, string? dialogToken,
        long? anchoredPopupRootIdentity, CancellationToken token, TestingOwnedWindowScope? ownedWindowScope = null)
    {
        if (dialogToken is not null)
            throw new NotSupportedException("Control-state observation supports ordinary window controls, not scoped dialogs.");
        return StartValueActionAsync(new GubbTestStep("read exact control state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe exact control state" });
            return await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
        }, token, anchoredPopupRootIdentity, ownedWindowScope: ownedWindowScope);
    }

    internal Task<GubbTestControlDetails> ReadControlDetailsAsync(string id, CancellationToken token) =>
        ReadControlDetailsAsync(id, null, token);

    internal Task<GubbTestControlDetails> ReadTargetControlDetailsAsync(GubbTestTarget target,
        CancellationToken token)
    {
        GubbTestExactTarget exactTarget = ValidateExactTarget(target);
        return ReadControlDetailsAsync(exactTarget.Id, exactTarget, token);
    }

    private Task<GubbTestControlDetails> ReadControlDetailsAsync(string? id, GubbTestExactTarget? exactTarget,
        CancellationToken token)
    {
        if (id is null && exactTarget is null)
            throw new ArgumentException("Control details require an ID or an inspected target.", nameof(id));

        return StartValueActionAsync(new GubbTestStep("read declared control details", id is null ? null : clean(id)),
            async (attempt, deadline) =>
            {
                Update(attempt, step => step with { Phase = "observe declared control details" });
                var (_, details) = await ReadControlDetailsWithinActionAsync(
                    id, exactTarget, attempt, deadline).ConfigureAwait(false);
                return details;
            }, token, exactTarget: exactTarget);
    }

    private async Task<(TestingObservation Observation, GubbTestControlDetails Details)>
        ReadControlDetailsWithinActionAsync(string? id, GubbTestExactTarget? exactTarget,
            ActionAttempt attempt, CancellationToken token)
    {
        var request = new TestingRequest(id)
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
        };
        while (true)
        {
            TestingObservation observation = exactTarget is null
                ? await ObserveAsync(request, attempt, token, allowUnsupported: true,
                    allowAmbiguous: true, allowStale: true, allowClosed: true,
                    recordText: false).ConfigureAwait(false)
                : await ObserveTargetAsync(request, attempt, token, allowUnsupported: true,
                    allowAmbiguous: true, allowStale: true, allowClosed: true,
                    recordText: false).ConfigureAwait(false);
            if (observation.ControlInspectionProtocol != TestingProtocol.ControlInspectionProtocolName)
                throw new NotSupportedException("The application host does not support declared control inspection.");
            if (observation.Status == "not-ready")
            {
                if (observation.Element is not null || observation.ControlInspection is not null)
                    throw new InvalidDataException("The host returned control details with a not-ready status.");
                Update(attempt, step => step with { Phase = "wait for declared control details" });
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            return (observation, ProjectControlDetails(observation, id, exactTarget));
        }
    }

    private GubbTestControlDetails ProjectControlDetails(TestingObservation observation, string? requestedId,
        GubbTestExactTarget? requestedTarget)
    {
        if (observation.Status == "closed")
            throw new InvalidOperationException("The application window is closed; control details are unavailable.");
        if (observation.ControlInspectionProtocol != TestingProtocol.ControlInspectionProtocolName)
            throw new NotSupportedException("The application host does not support declared control inspection.");
        if (observation.Status != "ok" || observation.Window is not { } window ||
            observation.Element is not { } element || observation.ControlInspection is not { } details)
            throw new InvalidOperationException(CleanControlStateDetail(observation.Detail) ??
                $"Control detail observation returned '{clean(observation.Status)}'.");
        if (element.Text is not null || element.TextSupported)
            throw new InvalidDataException("The host returned text with declared control details.");
        if (requestedId is not null && element.Id != requestedId)
            throw new InvalidDataException("The host returned details for a different control ID.");
        if (observation.ExactTargetProtocol != TestingProtocol.ExactTargetProtocolName ||
            observation.ExactTarget is not { } reference || reference.WindowId != window.Id)
            throw new InvalidDataException("The host returned details without a valid exact control reference.");
        bool invalidIdentity = reference.RootIdentity <= 0 || reference.RootAttachment <= 0 ||
            reference.Identity <= 0 || reference.Attachment <= 0 ||
            reference.ParentIdentity is <= 0 || reference.NearestInstanceIdentity is <= 0;
        if (invalidIdentity)
            throw new InvalidDataException("The host returned details with invalid control identity values.");
        if (requestedTarget is null)
        {
            if (reference.Scope != TestingProtocol.LiveInspectionWindowScopeName ||
                reference.Marker is not null || reference.ComboBoxOwner is not null)
                throw new InvalidDataException("The host returned an invalid reference for an exact-ID control read.");
        }
        else if (requestedTarget.Reference != reference)
        {
            throw new InvalidOperationException("The inspected control changed before its details were read.");
        }
        if (details.Status == "failed")
            throw new InvalidOperationException(CleanControlStateDetail(details.Detail) ??
                "The control could not provide its declared details.");
        if (details.Status != "ok" || details.Values is null)
            throw new InvalidDataException("The host returned an invalid declared control details result.");
        if (details.Values.Count > ControlInspectionLimits.MaximumValues)
            throw new InvalidDataException("The host returned too many declared control values.");
        if (details.Regions is null || details.Regions.Count > ControlInspectionLimits.MaximumRegions)
            throw new InvalidDataException("The host returned too many or missing declared control regions.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        var values = new GubbTestControlDetailValue[details.Values.Count];
        for (int index = 0; index < details.Values.Count; index++)
        {
            TestingControlInspectionValue? value = details.Values[index];
            if (value is null || string.IsNullOrEmpty(value.Name) || value.Name.IndexOf('\0') >= 0 ||
                value.Name.Length > ControlInspectionLimits.MaximumNameLength || !names.Add(value.Name))
                throw new InvalidDataException("The host returned an invalid or duplicate declared control value name.");
            if (value.Kind is not ("integer" or "boolean"))
                throw new InvalidDataException("The host returned an unknown declared control value type.");

            GubbTestInspectionValueStatus status = value.Status switch
            {
                "ok" => GubbTestInspectionValueStatus.Available,
                "unavailable" => GubbTestInspectionValueStatus.Unavailable,
                _ => throw new InvalidDataException("The host returned an unknown declared control value status.")
            };
            bool hasInteger = value.IntegerValue.HasValue;
            bool hasBoolean = value.BooleanValue.HasValue;
            if (status == GubbTestInspectionValueStatus.Unavailable && (hasInteger || hasBoolean) ||
                status == GubbTestInspectionValueStatus.Available &&
                (value.Kind == "integer" ? !hasInteger || hasBoolean : !hasBoolean || hasInteger))
                throw new InvalidDataException("The host returned a declared control value inconsistent with its type and status.");
            values[index] = new GubbTestControlDetailValue(value.Name, value.Kind, status,
                value.IntegerValue, value.BooleanValue);
        }

        var regionNames = new HashSet<string>(StringComparer.Ordinal);
        var regions = new GubbTestControlDetailRegion[details.Regions.Count];
        for (int index = 0; index < details.Regions.Count; index++)
        {
            TestingControlInspectionRegion? region = details.Regions[index];
            if (region is null || string.IsNullOrEmpty(region.Name) || region.Name.IndexOf('\0') >= 0 ||
                region.Name.Length > ControlInspectionLimits.MaximumNameLength || !regionNames.Add(region.Name))
                throw new InvalidDataException("The host returned an invalid or duplicate control region key.");
            GubbTestBounds localBounds = ValidateBounds(region.LocalBounds, "local control region bounds") ??
                throw new InvalidDataException("The host omitted local control region bounds.");
            GubbTestBounds? clippedBounds = ValidateBounds(region.ClippedBounds, "clipped control region bounds");
            regions[index] = new GubbTestControlDetailRegion(region.Name, localBounds, clippedBounds);
        }

        var exact = new GubbTestExactTarget(this, element.Id, reference);
        return new GubbTestControlDetails(new GubbTestTarget(exact), Array.AsReadOnly(values))
        {
            Regions = Array.AsReadOnly(regions)
        };
    }

    internal Task<(GubbTestControlState State, string? Detail)> ReadControlStateWithDetailAsync(
        string id, CancellationToken token)
    {
        return StartValueActionAsync(new GubbTestStep("read exact ComboBox selection state", clean(id)), async (attempt, deadline) =>
        {
            while (true)
            {
                Update(attempt, step => step with { Phase = "observe exact ComboBox selection state" });
                (GubbTestControlState state, string? detail) =
                    await ReadControlStateWithinActionWithDetailAsync(id, attempt, deadline).ConfigureAwait(false);
                if (state.Status != GubbTestControlStateStatus.NotReady) return (state, detail);
                Update(attempt, step => step with { Phase = "wait for exact ComboBox selection state" });
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
        }, token);
    }

    internal Task<GubbTestCalendarDateState> ReadCalendarDateStateAsync(string id, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read Calendar or DatePicker date state", clean(id)), async (attempt, deadline) =>
        {
            var request = new TestingRequest(id)
            {
                CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName
            };
            TestingObservation observation;

            while (true)
            {
                Update(attempt, step => step with { Phase = "observe exact Calendar or DatePicker date state" });
                observation = await ObserveAsync(request, attempt, deadline, recordText: false)
                    .ConfigureAwait(false);
                if (observation.Status == "closed")
                    throw new InvalidOperationException("The application window is closed; Calendar date state is unavailable.");
                if (observation.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName)
                    throw new NotSupportedException($"The application host does not support Calendar date protocol '{TestingProtocol.CalendarDateProtocolName}'.");
                if (observation.Status != "not-ready") break;

                if (observation.Element is not null || observation.CalendarDate is not null ||
                    observation.CalendarDateAdmission is not null)
                {
                    throw new InvalidDataException("The host returned Calendar date facts with a not-ready status.");
                }

                Update(attempt, step => step with { Phase = "wait for Calendar or DatePicker date state" });
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }

            if (observation.Status == "missing")
            {
                if (observation.Window is null || observation.Element is not null || observation.CalendarDate is not null)
                    throw new InvalidDataException("The host returned an unverified missing Calendar date state.");
                throw new InvalidOperationException($"Calendar or DatePicker ID '{clean(id)}' is missing.");
            }
            if (observation.Status != "ok" || observation.Window is not { } window || observation.Element is not { } element ||
                element.Id != id || element.Kind is not ("Calendar" or "DatePicker") || observation.CalendarDate is not { } state)
                throw new InvalidDataException("The host accepted Calendar date observation without a complete exact-ID state.");
            if (state.OwnerIdentity <= 0 || state.OwnerAttachment <= 0 || state.WindowRevision != window.Revision ||
                state.WindowId != window.Id || state.ValueRevision < 0 || state.PopupGeneration is <= 0 ||
                state.MappingRevision is < 0 || !TryDate(state.SelectedDate, allowEmpty: true, out DateOnly? selected) ||
                !TryDate(state.MinimumDate, allowEmpty: false, out DateOnly? minimum) ||
                !TryDate(state.MaximumDate, allowEmpty: false, out DateOnly? maximum) ||
                minimum is null || maximum is null || minimum.Value > maximum.Value ||
                state.PopupGeneration.HasValue && (!state.MappingRevision.HasValue || string.IsNullOrEmpty(state.DisplayMonth)) ||
                state.MappingRevision.HasValue != !string.IsNullOrEmpty(state.DisplayMonth) ||
                !TryDate(state.DisplayMonth ?? string.Empty, allowEmpty: true, out DateOnly? displayMonth) ||
                !TryDate(state.CalendarSelectedDate ?? string.Empty, allowEmpty: true, out DateOnly? calendarSelected) ||
                !TryDate(state.CandidateDate ?? string.Empty, allowEmpty: true, out DateOnly? candidate))
                throw new InvalidDataException("The host returned invalid Calendar date state or identity context.");
            return new GubbTestCalendarDateState(element.Kind, state.OwnerIdentity, state.OwnerAttachment,
                state.WindowRevision, state.WindowId, state.ValueRevision, selected,
                minimum.Value, maximum.Value, state.Enabled, state.Visible, state.PopupGeneration,
                state.MappingRevision, displayMonth, calendarSelected, candidate);
        }, token);

    internal Task<bool> IsCalendarDateLocatorCurrentAsync(string id, TestingCalendarDateTarget target,
        CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("check Calendar date locator", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "recheck exact Calendar date locator" });
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
                CalendarDateTarget = target
            }, attempt, deadline, recordText: false, allowUnsupported: true, allowClosed: true).ConfigureAwait(false);
            if (observation.Status == "missing")
            {
                if (observation.Window is null || observation.Element is not null || observation.CalendarDate is not null)
                    throw new InvalidDataException("The host returned an unverified missing Calendar date locator response.");
                return false;
            }
            if (observation.Status == "not-ready")
            {
                if (observation.Element is not null || observation.CalendarDate is not null)
                    throw new InvalidDataException("The host returned Calendar date facts with a not-ready locator status.");
                return false;
            }
            if (observation.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName)
                throw new NotSupportedException($"The application host does not support Calendar date protocol '{TestingProtocol.CalendarDateProtocolName}'.");
            if (observation.Status is "closed" or "unsupported")
            {
                bool verifiedWindow = observation.Status == "closed"
                    ? observation.Window is null || observation.Window.Id == target.WindowId
                    : observation.Window is { } terminalWindow && terminalWindow.Id == target.WindowId;
                if (!verifiedWindow || observation.Element is not null || observation.CalendarDate is not null ||
                    observation.CalendarDateAdmission is not null)
                    throw new InvalidDataException("The host returned an unverified terminal Calendar date locator response.");
                return false;
            }
            if (observation.Status != "ok" || observation.Element?.Id != id || observation.CalendarDate is null ||
                observation.CalendarDateAdmission is not { } admission)
                throw new InvalidDataException("The host did not return an exact Calendar date locator admission.");
            return admission.Admitted;
        }, token);

    internal Task ClickCalendarDateAsync(GubbTestCalendarDateLocator locator, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("Calendar date click", clean(locator.CalendarId)),
            (attempt, deadline) => ClickCalendarDateCoreAsync(locator, attempt, deadline), token);

    internal Task RefuseCalendarDateScopeAsync(string id, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("Calendar date click", clean(id)), (attempt, _) =>
        {
            Update(attempt, step => step with { Phase = "refused before native input", Status = "refused-owner-scope",
                Error = "The date locator belongs to a different Calendar tester scope." });
            throw new InvalidOperationException("The date locator belongs to a different Calendar tester scope.");
        }, token);

    internal Task PressCalendarDatePopupKeyAsync(GubbTestCalendarDateLocator locator, GubbTestKey key, CancellationToken token) =>
        StartActionAsync(new GubbTestStep($"DatePicker popup key {key}", clean(locator.CalendarId)),
            (attempt, deadline) => PressCalendarDatePopupKeyCoreAsync(locator, key, attempt, deadline), token);

    private static bool TryDate(string? value, bool allowEmpty, out DateOnly? date)
    {
        date = null;
        if (allowEmpty && value == "") return true;
        if (value is null || !DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateOnly parsed) ||
            parsed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) != value) return false;
        date = parsed;
        return true;
    }

    internal Task PressSliderArrowAsync(string id, GubbTestKey key, CancellationToken token) =>
        PressValueControlKeyAsync(id, "Slider", key, token, GubbTestKey.Left, GubbTestKey.Right);

    internal Task PressNumericUpDownStepAsync(string id, GubbTestKey key, CancellationToken token) =>
        PressValueControlKeyAsync(id, "NumericUpDown", key, token, GubbTestKey.Up, GubbTestKey.Down);

    internal Task PressDomainUpDownStepAsync(string id, GubbTestKey key, CancellationToken token) =>
        PressValueControlKeyAsync(id, "DomainUpDown", key, token, GubbTestKey.Up, GubbTestKey.Down);

    internal Task DragSliderToAsync(string id, int targetValue, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("drag Slider thumb", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "verify exact Slider before thumb drag" });
            GubbTestControlState state = await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
            if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "Slider" ||
                state.Enabled != true || state.Value is not { Value: { } current, Minimum: { } minimum, Maximum: { } maximum })
                throw new InvalidOperationException($"Element '{clean(id)}' is not a present, enabled Slider with typed value state; no pointer input was sent.");
            if (targetValue < minimum || targetValue > maximum)
                throw new ArgumentOutOfRangeException(nameof(targetValue), "The target Slider value must be within its currently observed range.");
            if (targetValue == current)
            {
                Update(attempt, step => step with { Phase = "Slider drag is a no-op", ObservedText = clean($"value remains {current}") });
                return;
            }
            TestingSliderActionTarget target = CreateSliderActionTarget(state, current, targetValue);
            await DragSliderToCoreAsync(id, state, target, attempt, deadline).ConfigureAwait(false);
        }, token);

    internal Task DragRangeSliderThumbToAsync(string id, bool lowerThumb, int targetValue, CancellationToken token) =>
        StartActionAsync(new GubbTestStep($"drag RangeSlider {(lowerThumb ? "lower" : "upper")} thumb", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "verify exact RangeSlider before thumb drag" });
            GubbTestControlState state = await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
            if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "RangeSlider" ||
                state.Enabled != true || state.Value is not
                    { Minimum: { } minimum, Maximum: { } maximum, LowerValue: { } lower, UpperValue: { } upper })
                throw new InvalidOperationException($"Element '{clean(id)}' is not a present, enabled RangeSlider with typed value state; no pointer input was sent.");
            int current = lowerThumb ? lower : upper;
            int other = lowerThumb ? upper : lower;
            bool outsideRange = targetValue < minimum || targetValue > maximum;
            bool crossesOtherEnd = lowerThumb ? targetValue > other : targetValue < other;
            if (outsideRange || crossesOtherEnd)
                throw new ArgumentOutOfRangeException(nameof(targetValue), "The target must remain within the selected RangeSlider end and its other end.");
            if (targetValue == current)
            {
                Update(attempt, step => step with { Phase = "RangeSlider drag is a no-op", ObservedText = clean($"value remains {current}") });
                return;
            }

            TestingSliderActionTarget target = CreateSliderActionTarget(state, current, targetValue) with
            {
                OtherValue = other,
                LowerThumb = lowerThumb
            };
            await DragSliderToCoreAsync(id, state, target, attempt, deadline).ConfigureAwait(false);
        }, token);

    private static TestingSliderActionTarget CreateSliderActionTarget(GubbTestControlState state,
        int currentValue, int targetValue)
    {
        if (state.Identity is not { } identity || state.Attachment is not { } attachment)
            throw new InvalidDataException("The slider state is missing its identity or attachment.");
        return new TestingSliderActionTarget(identity, attachment, currentValue, targetValue);
    }

    private protected static bool MatchesSliderValues(TestingControlState state, TestingSliderActionTarget target,
        int activeValue)
    {
        if (target.OtherValue is not { } otherValue)
            return state.Value?.Value == activeValue;
        int lowerValue = target.LowerThumb ? activeValue : otherValue;
        int upperValue = target.LowerThumb ? otherValue : activeValue;
        return state.Value?.LowerValue == lowerValue && state.Value?.UpperValue == upperValue;
    }

    internal Task<GubbTestListViewResizeResult> ResizeListViewFirstColumnToAsync(string id, double targetWidth, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("resize ListView first column", clean(id)), async (attempt, deadline) =>
        {
            if (!double.IsFinite(targetWidth) || targetWidth <= ListViewStartWidth || targetWidth > MaximumListViewWidth)
                throw new ArgumentOutOfRangeException(nameof(targetWidth),
                    $"The first-column target width must be greater than {ListViewStartWidth} and at most {MaximumListViewWidth} logical pixels.");
            Update(attempt, step => step with { Phase = "verify exact ListView before divider drag" });
            GubbTestControlState state = await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
            if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "ListView" ||
                state.Identity is not { } identity || state.Attachment is not { } attachment ||
                state.Enabled != true || state.Visible != true)
                throw new InvalidOperationException($"Element '{clean(id)}' is not the present, enabled ListView fixture; no pointer input was sent.");
            var target = new TestingListViewResizeTarget(identity, attachment, 0, ListViewFirstColumnCaption,
                ListViewStartWidth, ListViewNeighbourWidth, targetWidth);
            return await ResizeListViewFirstColumnCoreAsync(id, state, target, attempt, deadline).ConfigureAwait(false);
        }, token);

    internal Task<GubbTestSplitContainerState> ResizeSplitContainerDividerToAsync(string id, double targetFirstSize,
        CancellationToken token) => StartValueActionAsync(new GubbTestStep("resize SplitContainer divider", clean(id)),
        async (attempt, deadline) =>
        {
            if (!double.IsFinite(targetFirstSize) || targetFirstSize < 0)
                throw new ArgumentOutOfRangeException(nameof(targetFirstSize));
            Update(attempt, step => step with { Phase = "verify exact SplitContainer before divider drag" });
            GubbTestControlState state = await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
            if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "SplitContainer" ||
                state.Identity is not { } identity || state.Attachment is not { } attachment ||
                state.Enabled != true || state.Visible != true || state.SplitContainer is not { } split)
                throw new InvalidOperationException($"Element '{clean(id)}' is not the present, enabled SplitContainer fixture; no pointer input was sent.");
            double combinedPaneSize = split.FirstSize + split.SecondSize;
            double maximum = combinedPaneSize - split.MinimumSecondSize;
            if (targetFirstSize < split.MinimumFirstSize || targetFirstSize > maximum ||
                Math.Abs(targetFirstSize - split.FirstSize) < 1e-6)
                throw new InvalidOperationException("The SplitContainer divider target is outside its committed pane range or is a no-op; no pointer input was sent.");
            return await ResizeSplitContainerDividerCoreAsync(id, state, identity, attachment,
                targetFirstSize, attempt, deadline).ConfigureAwait(false);
        }, token);

    private Task PressValueControlKeyAsync(string id, string kind, GubbTestKey key, CancellationToken token,
        GubbTestKey firstKey, GubbTestKey secondKey)
    {
        if (key != firstKey && key != secondKey) throw new ArgumentOutOfRangeException(nameof(key));
        return StartActionAsync(new GubbTestStep($"press {kind} arrow", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = $"verify exact focused {kind} before arrow input" });
            GubbTestControlState state = await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
            bool focused = kind is "NumericUpDown" or "DomainUpDown"
                ? state.Value?.EditorFocused == true
                : state.Focused == true;
            if (state.Status != GubbTestControlStateStatus.Present || state.Kind != kind ||
                state.Enabled != true || !focused)
                throw new InvalidOperationException($"Element '{clean(id)}' is not the current focused, enabled {kind}; no key was sent.");
            await PressValueControlKeyCoreAsync(id, kind, key, state, attempt, deadline).ConfigureAwait(false);
        }, token);
    }

    internal Task ExpectControlStateAsync(string id, string? dialogToken, GubbTestControlStateExpectation expected,
        CancellationToken token) => ExpectControlStateAsync(id, dialogToken, expected, null, token);

    internal Task ExpectControlStateAsync(string id, string? dialogToken, GubbTestControlStateExpectation expected,
        long? anchoredPopupRootIdentity, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (dialogToken is not null)
            throw new NotSupportedException("Control-state waits support ordinary window controls, not scoped dialogs.");
        bool hasFacts = expected.Kind is not null || expected.Enabled.HasValue || expected.Visible.HasValue ||
            expected.Focused.HasValue || expected.PointerCandidateEligible.HasValue;
        if (expected.Kind is { Length: 0 or > 128 } || expected.Kind?.IndexOf('\0') >= 0 ||
            expected.Present == false && hasFacts ||
            expected.Present == null && !hasFacts && !expected.WaitForAppearance)
            throw new ArgumentException("The expected control state is contradictory or empty.", nameof(expected));
        if (expected.Present == false && expected.WaitForAppearance)
            throw new ArgumentException("An absence expectation cannot also wait for appearance.", nameof(expected));

        return StartActionAsync(new GubbTestStep("wait for exact control state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "wait for read-only control state" });
            while (true)
            {
                GubbTestControlState actual = await ReadControlStateWithinActionAsync(id, attempt, deadline).ConfigureAwait(false);
                if (actual.Status == GubbTestControlStateStatus.NotReady ||
                    actual.Status == GubbTestControlStateStatus.Missing && expected.WaitForAppearance)
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (expected.Present == false && actual.Status == GubbTestControlStateStatus.Missing) return;
                if (actual.Status == GubbTestControlStateStatus.Missing)
                    throw new InvalidOperationException($"No live control has ID '{clean(id)}'; set WaitForAppearance to wait for it.");
                if (actual.Status == GubbTestControlStateStatus.Present &&
                    (expected.Present is not false && (expected.Kind is null || expected.Kind == actual.Kind) &&
                     (expected.Enabled is null || expected.Enabled == actual.Enabled) &&
                     (expected.Visible is null || expected.Visible == actual.Visible) &&
                     (expected.Focused is null || expected.Focused == actual.Focused) &&
                     (expected.PointerCandidateEligible is null || expected.PointerCandidateEligible == actual.PointerCandidateEligible)))
                    return;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
        }, token, anchoredPopupRootIdentity);
    }

    protected async Task<GubbTestControlState> ReadControlStateWithinActionAsync(string id, ActionAttempt attempt,
        CancellationToken deadline) =>
        (await ReadControlStateWithinActionWithDetailAsync(id, attempt, deadline).ConfigureAwait(false)).State;

    private async Task<(GubbTestControlState State, string? Detail)> ReadControlStateWithinActionWithDetailAsync(
        string id, ActionAttempt attempt, CancellationToken deadline)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, attempt, deadline, recordText: false).ConfigureAwait(false);
        if (observation.Status == "not-ready")
        {
            if (observation.Element is not null || observation.ControlState is not null)
                throw new InvalidDataException("The host returned control facts with a not-ready status.");
            ClearControlFacts(attempt);
            return (new GubbTestControlState(GubbTestControlStateStatus.NotReady), CleanControlStateDetail(observation.Detail));
        }
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The application host does not support control-state protocol 'gubb-control-state-v1'.");
        if (observation.Status == "missing")
        {
            if (observation.Window is null || observation.Element is not null || observation.ControlState is not null)
                throw new InvalidDataException("The host returned an unverified missing control-state response.");
            ClearControlFacts(attempt);
            return (new GubbTestControlState(GubbTestControlStateStatus.Missing), CleanControlStateDetail(observation.Detail));
        }
        if (observation.Status != "ok" || observation.Element is not { } element || element.Id != id ||
            observation.Window is not { } window || observation.ControlState is not { } state)
            throw new InvalidDataException("The host accepted control-state observation without a complete exact-ID state.");
        if (state.Identity <= 0 || state.Attachment <= 0 || state.WindowRevision < 0 || state.WindowId != window.Id ||
            state.WindowRevision != window.Revision || element.Kind.Length is 0 or > 128)
            throw new InvalidDataException("The host returned invalid control identity or revision context.");
        if (element.Text is not null || element.TextSupported || element.Enabled != state.Enabled ||
            element.Visible != state.Visible || element.Focused != state.Focused)
            throw new InvalidDataException("The host returned text or inconsistent element facts for control-state observation.");
        GubbTestControlValue? value = ValidateControlValue(element.Kind, state.Value);
        GubbTestBounds? bounds = ValidateBounds(state.Bounds, "committed control bounds");
        GubbTestBounds? clip = ValidateBounds(state.ClipBounds, "effective clipped control bounds");
        if (bounds is null != (clip is null)) throw new InvalidDataException("The host returned incomplete control geometry.");
        if (state.PointerCandidateEligible && (!state.Enabled || !state.Visible || clip is not { Width: > 0, Height: > 0 }))
            throw new InvalidDataException("The host returned a pointer candidate for a disabled, hidden or fully clipped control.");
        (GubbTestCaptionStatus? captionStatus, string? caption) =
            ValidateDirectCaption(state.CaptionStatus, state.Caption, state.Visible);
        if (bounds is { } placed && clip is { } visible &&
            (visible.Width > 0 && (visible.Left < placed.Left || visible.Left + visible.Width > placed.Left + placed.Width) ||
             visible.Height > 0 && (visible.Top < placed.Top || visible.Top + visible.Height > placed.Top + placed.Height)))
            throw new InvalidDataException("The host returned clipped control bounds outside the committed bounds.");
        GubbTestSplitContainerState? splitContainer = ValidateSplitContainerState(element.Kind, state.SplitContainer);
        Update(attempt, step => step with
        {
            ElementKind = clean(element.Kind), ElementEnabled = state.Enabled, ElementVisible = state.Visible,
            ElementFocused = state.Focused, ElementPointerCandidateEligible = state.PointerCandidateEligible,
            ElementIdentity = state.Identity, ElementAttachment = state.Attachment, ElementRevision = state.WindowRevision,
            ElementWindowId = clean(state.WindowId),
            TargetLeft = bounds?.Left, TargetTop = bounds?.Top, TargetWidth = bounds?.Width, TargetHeight = bounds?.Height,
            TargetClipLeft = clip?.Left, TargetClipTop = clip?.Top, TargetClipWidth = clip?.Width, TargetClipHeight = clip?.Height
        });
        GubbTestControlState projected = new(GubbTestControlStateStatus.Present, clean(element.Kind), state.Enabled,
            state.Visible, state.Focused, state.PointerCandidateEligible, state.Identity, state.Attachment,
            state.WindowRevision, clean(state.WindowId), bounds, clip)
        {
            Caption = caption,
            CaptionStatus = captionStatus,
            Value = value,
            SplitContainer = splitContainer
        };
        return (projected, CleanControlStateDetail(observation.Detail));
    }

    private string? CleanControlStateDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return null;
        const int maximumLength = 512;
        string cleaned = clean(detail);
        return cleaned.Length <= maximumLength ? cleaned : cleaned[..maximumLength];
    }

    protected GubbTestSplitContainerState? ValidateSplitContainerState(string kind, TestingSplitContainerState? state)
    {
        if (kind != "SplitContainer")
        {
            if (state is not null) throw new InvalidDataException("The host returned SplitContainer facts for another control kind.");
            return null;
        }
        if (state is null) return null;
        if (state.Orientation is not ("left-right" or "top-bottom") ||
            state.DividerIdentity <= 0 || state.DividerAttachment <= 0 || state.FirstPaneIdentity <= 0 ||
            state.FirstPaneAttachment <= 0 || state.SecondPaneIdentity <= 0 || state.SecondPaneAttachment <= 0 ||
            !double.IsFinite(state.FirstSize) || state.FirstSize < 0 || !double.IsFinite(state.SecondSize) || state.SecondSize < 0 ||
            !double.IsFinite(state.PreferredFirstSize) || state.PreferredFirstSize < 0 ||
            !double.IsFinite(state.MinimumFirstSize) || state.MinimumFirstSize < 0 ||
            !double.IsFinite(state.MinimumSecondSize) || state.MinimumSecondSize < 0 ||
            !double.IsFinite(state.DividerThickness) || state.DividerThickness <= 0 ||
            state.CaptureActive != state.CaptureOperationIdentity.HasValue ||
            state.CaptureOperationIdentity is <= 0 || state.CapturePointerX.HasValue != state.CapturePointerY.HasValue ||
            state.CaptureActive != state.CapturePointerX.HasValue ||
            new[] { state.CapturePointerX, state.CapturePointerY }.Any(value => value.HasValue && !double.IsFinite(value.Value)))
            throw new InvalidDataException("The host returned incomplete or invalid SplitContainer facts.");
        GubbTestBounds bounds = ValidateBounds(state.Bounds, "SplitContainer bounds") ?? throw new InvalidDataException("SplitContainer bounds are missing.");
        GubbTestBounds clip = ValidateBounds(state.ClipBounds, "SplitContainer clip") ?? throw new InvalidDataException("SplitContainer clip is missing.");
        GubbTestBounds divider = ValidateBounds(state.DividerBounds, "SplitContainer divider bounds") ?? throw new InvalidDataException("SplitContainer divider bounds are missing.");
        GubbTestBounds dividerClip = ValidateBounds(state.DividerClipBounds, "SplitContainer divider clip") ?? throw new InvalidDataException("SplitContainer divider clip is missing.");
        if (divider.Width <= 0 || divider.Height <= 0 || dividerClip.Width <= 0 || dividerClip.Height <= 0 ||
            dividerClip.Left < divider.Left || dividerClip.Top < divider.Top ||
            dividerClip.Left + dividerClip.Width > divider.Left + divider.Width ||
            dividerClip.Top + dividerClip.Height > divider.Top + divider.Height)
            throw new InvalidDataException("The host returned invalid committed SplitContainer divider geometry.");
        return new GubbTestSplitContainerState(state.Orientation, bounds, clip, divider, dividerClip,
            state.FirstSize, state.SecondSize, state.PreferredFirstSize, state.MinimumFirstSize,
            state.MinimumSecondSize, state.DividerThickness, state.DividerIdentity, state.DividerAttachment,
            state.FirstPaneIdentity, state.FirstPaneAttachment, state.SecondPaneIdentity, state.SecondPaneAttachment,
            state.CaptureActive, state.CaptureOperationIdentity, state.CapturePointerX, state.CapturePointerY);
    }

    private GubbTestControlValue? ValidateControlValue(string kind, TestingControlValue? value)
    {
        if (value is null) return null;
        if (kind != "CheckBox" && value.IsIndeterminate.HasValue)
            throw new InvalidDataException($"The host returned invalid typed value state for '{clean(kind)}'.");
        bool valid = value.Kind switch
        {
            "Slider" => value.IsChecked is null && value.Value.HasValue && value.Minimum.HasValue &&
                value.Maximum.HasValue && value.Minimum.Value <= value.Maximum.Value &&
                value.Value.Value >= value.Minimum.Value && value.Value.Value <= value.Maximum.Value &&
                value.EditorFocused is null &&
                value.DecimalValue is null && value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null &&
                HasNoDomainValue(value),
            "RangeSlider" => value.IsChecked is null && value.Value is null && value.Minimum.HasValue &&
                value.Maximum.HasValue && value.Minimum.Value <= value.Maximum.Value &&
                value.LowerValue.HasValue && value.UpperValue.HasValue &&
                value.Minimum.Value <= value.LowerValue.Value && value.LowerValue.Value <= value.UpperValue.Value &&
                value.UpperValue.Value <= value.Maximum.Value && value.EditorFocused is null &&
                value.DecimalValue is null && value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null &&
                HasNoListValue(value),
            "Rating" => value.IsChecked is null && value.Value is >= 0 && value.Minimum == 0 &&
                value.Maximum is > 0 && value.Value.Value <= value.Maximum.Value && value.EditorFocused is null &&
                value.DecimalValue is null && value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null &&
                HasNoDomainValue(value),
            "ProgressBar" => value.IsChecked is null && value.Value is >= 0 and <= 100 &&
                value.Minimum == 0 && value.Maximum == 100 && value.DecimalValue is null &&
                value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null && value.EditorFocused is null &&
                HasNoDomainValue(value),
            "NumericUpDown" => value.IsChecked is null && value.Value is null && value.Minimum is null && value.Maximum is null &&
                value.EditorFocused.HasValue &&
                value.DecimalValue.HasValue && value.DecimalMinimum.HasValue && value.DecimalMaximum.HasValue && value.Increment is > 0 &&
                value.DecimalMinimum.Value <= value.DecimalMaximum.Value && value.DecimalValue.Value >= value.DecimalMinimum.Value &&
                value.DecimalValue.Value <= value.DecimalMaximum.Value && HasNoDomainValue(value),
            "DomainUpDown" => value.IsChecked is null && value.Value is null && value.Minimum is null && value.Maximum is null &&
                value.DecimalValue is null && value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null &&
                value.EditorFocused.HasValue && HasValidSelectedItem(value),
            "ComboBox" => value.IsChecked is null && value.Value is null && value.Minimum is null && value.Maximum is null &&
                value.DecimalValue is null && value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null &&
                value.EditorFocused is null && HasValidSelectedItem(value),
            "DropDownList" => value.IsChecked is null && value.Value is null && value.Minimum is null && value.Maximum is null &&
                value.DecimalValue is null && value.DecimalMinimum is null && value.DecimalMaximum is null && value.Increment is null &&
                value.EditorFocused is null && HasValidSelectedItem(value),
            "CheckBox" => value.IsChecked.HasValue && (value.IsIndeterminate is null || value.IsIndeterminate == false || value.IsChecked == true) && value.Value is null &&
                value.Minimum is null && value.Maximum is null && value.DecimalValue is null && value.DecimalMinimum is null &&
                value.DecimalMaximum is null && value.Increment is null && value.EditorFocused is null && HasNoDomainValue(value),
            "RadioButton" or "ToggleButton" => value.IsChecked.HasValue && value.Value is null &&
                value.Minimum is null && value.Maximum is null && value.DecimalValue is null && value.DecimalMinimum is null &&
                value.DecimalMaximum is null && value.Increment is null && value.EditorFocused is null && HasNoDomainValue(value),
            _ => false
        };
        if (!valid || value.Kind != kind)
            throw new InvalidDataException($"The host returned invalid typed value state for '{clean(kind)}'.");
        return new GubbTestControlValue(value.IsChecked, value.Value, value.Minimum, value.Maximum,
            value.DecimalValue, value.DecimalMinimum, value.DecimalMaximum, value.Increment)
        {
            EditorFocused = value.EditorFocused,
            SelectedIndex = value.SelectedIndex,
            ItemCount = value.ItemCount,
            SelectedItem = value.SelectedItem,
            SelectedItemLength = value.SelectedItemLength,
            SelectedItemOmitted = value.SelectedItemOmitted,
            ContentRevision = value.ContentRevision,
            IsIndeterminate = value.IsIndeterminate,
            LowerValue = value.LowerValue,
            UpperValue = value.UpperValue
        };
    }

    private static bool HasNoDomainValue(TestingControlValue value) => HasNoListValue(value) &&
        value.LowerValue is null && value.UpperValue is null;

    private static bool HasNoListValue(TestingControlValue value) => value.SelectedIndex is null &&
        value.ItemCount is null && value.SelectedItem is null && value.SelectedItemLength is null &&
        value.SelectedItemOmitted is null && value.ContentRevision is null;

    private static bool HasValidSelectedItem(TestingControlValue value) =>
        value.SelectedIndex is >= -1 && value.ItemCount is >= 0 && value.SelectedIndex < value.ItemCount &&
        value.ContentRevision is >= 0 && value.SelectedItemOmitted.HasValue &&
        (value.SelectedIndex == -1
            ? value.SelectedItem is null && value.SelectedItemLength is null && value.SelectedItemOmitted == false
            : value.SelectedItemLength is >= 0 &&
              value.SelectedItemOmitted == (value.SelectedItemLength > TestingProtocol.MaximumControlValueTextLength) &&
              (value.SelectedItemOmitted == true ? value.SelectedItem is null :
                  value.SelectedItem is { } selected && selected.Length == value.SelectedItemLength));

    private static GubbTestBounds? ValidateBounds(TestingBounds? value, string name)
    {
        if (value is null) return null;
        if (!double.IsFinite(value.Left) || !double.IsFinite(value.Top) || !double.IsFinite(value.Width) ||
            !double.IsFinite(value.Height) || value.Width < 0 || value.Height < 0 ||
            !double.IsFinite(value.Left + value.Width) || !double.IsFinite(value.Top + value.Height))
            throw new InvalidDataException($"The host returned invalid {name}.");
        return new GubbTestBounds(value.Left, value.Top, value.Width, value.Height);
    }

    private void ClearControlFacts(ActionAttempt attempt) => Update(attempt, step => step with
    {
        ElementKind = null, ElementScope = null, ElementEnabled = null, ElementVisible = null, ElementFocused = null,
        ElementPointerCandidateEligible = null, ElementIdentity = null, ElementAttachment = null,
        ElementRevision = null, ElementWindowId = null,
        TargetLeft = null, TargetTop = null, TargetWidth = null, TargetHeight = null,
        TargetClipLeft = null, TargetClipTop = null, TargetClipWidth = null, TargetClipHeight = null,
        LogicalHitX = null, LogicalHitY = null, ScreenHitX = null, ScreenHitY = null
    });

    internal Task<GubbTestDialogPartState> ReadDialogPartStateAsync(string id, string? dialogToken,
        string? dialogPart, string? dialogLabel, CancellationToken token)
    {
        if (dialogToken is null || dialogPart is null)
            throw new NotSupportedException("Dialog-part state is available only for a generated part on a scoped dialog.");
        _ = ElementRequest(id, dialogPart, dialogLabel);
        return StartValueActionAsync(new GubbTestStep("read dialog part state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe generated dialog part state" });
            while (true)
            {
                TestingObservation observation = await ObserveAsync(ElementRequest(id, dialogPart, dialogLabel), attempt,
                    deadline, allowUnsupported: true, recordText: false, dialogToken: dialogToken).ConfigureAwait(false);
                if (observation.Status == "missing")
                    throw new InvalidOperationException($"No dialog part matches '{dialogPart}'.");
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status == "unsupported")
                    throw new NotSupportedException(clean(observation.Detail ?? "The dialog part state is unsupported."));
                if (observation.Element is not { } element)
                    throw new InvalidDataException("The host returned an incomplete generated dialog-part state.");
                if (dialogPart == "FileRow" && element.Selected is null)
                    throw new InvalidDataException("The host omitted the generated file row selection state.");
                _ = CheckPartIdentity(dialogPart, null, element);
                return new GubbTestDialogPartState(element.Visible, element.Enabled, element.Focused, element.Selected);
            }
        }, token);
    }

    internal Task<GubbTestMenuSnapshot?> ReadMenuAsync(CancellationToken token) => ReadMenuAsync(null, token);

    internal Task<GubbTestMenuSnapshot?> ReadMenuAsync(string? dialogToken, CancellationToken token)
    {
        ThrowIfDialogMenuUnsupported(dialogToken);
        return StartValueActionAsync<GubbTestMenuSnapshot?>(new GubbTestStep("read menu", null), async (attempt, deadline) =>
        {
            while (true)
            {
                (TestingObservation observation, bool actionProtocol) = await ReadNegotiatedMenuObservationAsync(attempt, deadline)
                    .ConfigureAwait(false);
                if (observation.Status == "ok") return ToPublicMenu(observation.Menu, actionProtocol);
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
        }, token);
    }

    internal Task<GubbTestMenuActionResult> ActivateMenuRowAsync(string headerId, string? exactLabel,
        GubbTestMenuRow? row, CancellationToken token) => ActivateMenuRowAsync(headerId, exactLabel, row, null, token);

    internal Task PressMenuKeyAsync(GubbTestMenuSnapshot expectedMenu, GubbTestKey key, string exactRowLabel,
        string? dialogToken, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expectedMenu);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactRowLabel);
        if (key is not (GubbTestKey.Down or GubbTestKey.Enter))
            throw new ArgumentOutOfRangeException(nameof(key), "Headerless menu navigation supports Down and Enter only.");
        if (dialogToken is not null || expectedMenu.HeaderId is not null || expectedMenu.ObservedMenu is not { } observed)
            throw new InvalidOperationException("Keyboard confirmation requires a current headerless menu snapshot on the main window.");

        TestingMenuRow[] matchingRows = observed.Rows.Where(row => row.Level == 0 && row.Label == exactRowLabel).ToArray();
        if (observed.HasOpenSubmenu || matchingRows.Length != 1 || matchingRows[0] is not
            { Kind: "action", Enabled: true } intendedRow)
            throw new InvalidOperationException("The intended enabled action is not a unique row in the current root menu.");
        if (key == GubbTestKey.Down && intendedRow.Selected)
            throw new InvalidOperationException("Down would move away from the already selected intended menu row.");
        if (key == GubbTestKey.Enter && !intendedRow.Selected)
            throw new InvalidOperationException("Enter requires the intended enabled menu row to be selected already.");

        return StartActionAsync(new GubbTestStep("press headerless menu key", clean(key.ToString())),
            (attempt, deadline) => PressMenuKeyCoreAsync(observed, key, exactRowLabel, attempt, deadline), token);
    }

    internal Task WheelMenuAsync(GubbTestMenuSnapshot expectedMenu, GubbTestMenuRow anchor, int detents,
        string? dialogToken, CancellationToken token)
    {
        ThrowIfDialogMenuUnsupported(dialogToken);
        ArgumentNullException.ThrowIfNull(expectedMenu);
        ArgumentNullException.ThrowIfNull(anchor);
        if (detents is < -8 or > 8 || detents == 0)
            throw new ArgumentOutOfRangeException(nameof(detents), "Wheel detents must be between -8 and -1 or 1 and 8.");
        if (expectedMenu.HeaderId is null || expectedMenu.ObservedMenu is null || anchor.ActionTarget is null)
            throw new InvalidOperationException("Menu wheel input requires an actionable snapshot from a registered menu-bar popup.");
        return StartActionAsync(new GubbTestStep("wheel registered menu pane", clean(expectedMenu.HeaderId))
        {
            WheelAxis = GubbTestWheelAxis.Vertical.ToString(),
            WheelDetents = detents
        },
            (attempt, deadline) => WheelMenuCoreAsync(expectedMenu.ObservedMenu, anchor, detents, attempt, deadline), token);
    }

    internal Task<GubbTestMenuActionResult> ActivateMenuRowAsync(string headerId, string? exactLabel,
        GubbTestMenuRow? row, string? dialogToken, CancellationToken token)
    {
        ThrowIfDialogMenuUnsupported(dialogToken);
        if (headerId.Length > 256) throw new ArgumentOutOfRangeException(nameof(headerId), "Menu header IDs are limited to 256 characters.");
        return StartValueActionAsync(new GubbTestStep("activate menu row", clean(exactLabel ?? row?.Label ?? "snapshot row")),
            async (attempt, deadline) =>
            {
                GubbTestMenuActionOutcome outcome = await ActivateMenuRowCoreAsync(headerId, exactLabel, row, attempt, deadline)
                    .ConfigureAwait(false);
                GubbTestStep step = attempt.Step;
                return new GubbTestMenuActionResult(outcome, step.AttemptedInputEvents, step.InsertedInputEvents);
            }, token);
    }

    internal Task DismissMenuAsync(string headerId, CancellationToken token) => DismissMenuAsync(headerId, null, token);

    internal Task DismissMenuAsync(string headerId, string? dialogToken, CancellationToken token)
    {
        ThrowIfDialogMenuUnsupported(dialogToken);
        if (headerId.Length > 256) throw new ArgumentOutOfRangeException(nameof(headerId), "Menu header IDs are limited to 256 characters.");
        return DismissMenuCoreAsync(headerId, null, dialogToken, token);
    }

    internal Task DismissMenuAsync(GubbTestMenuSnapshot expectedMenu, string? dialogToken, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expectedMenu);
        if (dialogToken is not null || expectedMenu.HeaderId is not null || expectedMenu.ObservedMenu is not { } expected)
            throw new InvalidOperationException("Headerless menu Escape requires its current main-window snapshot.");
        return DismissMenuCoreAsync(null, expected, dialogToken, token);
    }

    private Task DismissMenuCoreAsync(string? headerId, TestingMenuSnapshot? expectedMenu,
        string? dialogToken, CancellationToken token)
    {
        string label = headerId is null ? "headerless menu" : clean(headerId);
        return StartActionAsync(new GubbTestStep("dismiss menu", label), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "verify current root menu" });
            TestingObservation before = await ReadMenuObservationAsync(attempt, deadline).ConfigureAwait(false);
            TestingMenuSnapshot menu = before.Menu ?? throw new InvalidOperationException("There is no open menu to dismiss.");
            if ((headerId is not null && !string.Equals(menu.HeaderId, headerId, StringComparison.Ordinal)) ||
                (expectedMenu is not null && !MatchesMenuIdentity(menu, expectedMenu)))
                throw new InvalidOperationException("The open menu belongs to a different header.");
            if (menu.HasOpenSubmenu)
                throw new InvalidOperationException("The menu has an open submenu; one Escape would close only that submenu.");
            if (!menu.EscapeAdmission)
                throw new InvalidOperationException("Another modal, capture, focus, gesture, or close blocker prevents menu Escape.");
            if (before.Window is not { KeyboardFocused: true })
                throw new InvalidOperationException("The menu owner is not the focused native target; Escape was not sent.");

            TestingObservation confirmed = await ReadMenuObservationAsync(attempt, deadline).ConfigureAwait(false);
            if (!MatchesMenuIdentity(confirmed.Menu, menu) || confirmed.Menu is not { EscapeAdmission: true } ||
                confirmed.Window is not { KeyboardFocused: true })
                throw new InvalidOperationException("The verified menu or native keyboard focus changed before Escape.");
            await PressMenuEscapeAsync(menu, dialogToken, attempt, deadline).ConfigureAwait(false);

            Update(attempt, step => step with { Phase = "wait for exact menu dismissal and route restoration" });
            while (true)
            {
                TestingObservation latest = await ReadMenuObservationAsync(attempt, deadline).ConfigureAwait(false);
                if (latest.Menu is { } current && !MatchesMenuIdentity(current, menu))
                    throw new InvalidOperationException("A different menu replaced the verified popup during dismissal.");
                if (latest.Menu is null && latest.Window is { InputBlocked: false, KeyboardFocused: true }) return;
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
        }, token);
    }

    internal Task<GubbTestMenuSnapshot> OpenMenuAsync(string id, CancellationToken token) => OpenMenuAsync(id, null, token);

    internal Task<GubbTestMenuSnapshot> OpenMenuByKeyboardAsync(string id, string? dialogToken, CancellationToken token) =>
        OpenMenuAsync(id, dialogToken, keyboard: true, token);

    protected TestingWindow RequireRegisteredMenuBarHeader(TestingObservation observation, string headerId,
        long registrationId, long attachment, bool requireModeAdmission)
    {
        TestingWindow? window = observation.Window;
        TestingElement? element = observation.Element;
        bool acceptedStatus = observation.Status == "ok" || requireModeAdmission && observation.Status == "blocked";
        if (!acceptedStatus || window is not { KeyboardFocused: true } focusedWindow || element is not
                { MenuBarHeader: true, Enabled: true, Visible: true,
                    MenuBarRegistrationId: not null, MenuBarAttachment: not null } registeredElement)
            throw new InvalidOperationException($"The exact registered menu header '{clean(headerId)}' is not admitted for this key.");

        bool exactHeader = registeredElement.Id == headerId &&
            registeredElement.MenuBarRegistrationId == registrationId &&
            registeredElement.MenuBarAttachment == attachment;
        if (!exactHeader)
            throw new InvalidOperationException($"The exact registered menu header '{clean(headerId)}' is not admitted for this key.");

        bool keyIsAdmitted = requireModeAdmission
            ? registeredElement.MenuBarModeKeyAdmitted
            : !focusedWindow.InputBlocked;
        if (!keyIsAdmitted)
            throw new InvalidOperationException($"The exact registered menu header '{clean(headerId)}' is not admitted for this key.");

        return focusedWindow;
    }

    internal Task<GubbTestMenuSnapshot> OpenMenuAsync(string id, string? dialogToken, CancellationToken token)
        => OpenMenuAsync(id, dialogToken, keyboard: false, token);

    private Task<GubbTestMenuSnapshot> OpenMenuAsync(string id, string? dialogToken, bool keyboard, CancellationToken token)
    {
        ThrowIfDialogMenuUnsupported(dialogToken);
        if (id.Length > 256) throw new ArgumentOutOfRangeException(nameof(id), "Menu header IDs are limited to 256 characters.");
        string stepName = keyboard ? "open menu with F10 and Down" : "open menu";
        return StartValueActionAsync(new GubbTestStep(stepName, clean(id)), async (attempt, deadline) =>
        {
            TestingObservation initial;
            do
            {
                (initial, _) = await ReadNegotiatedMenuObservationAsync(attempt, deadline).ConfigureAwait(false);
                if (initial.Status == "not-ready") await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            } while (initial.Status == "not-ready");
            if (initial.Menu is not null)
                throw new InvalidOperationException("A menu is already open or the menu route is transitioning.");
            TestingObservation header = await ObserveAsync(new TestingRequest(id), attempt, deadline, dialogToken: dialogToken).ConfigureAwait(false);
            if (header is not { Status: "ok", Element: { MenuBarHeader: true, MenuBarRegistrationId: not null,
                MenuBarAttachment: not null, Enabled: true, Visible: true } } registeredHeader)
                throw new InvalidOperationException("The requested ID is not a live registered menu-bar header.");
            if (keyboard)
            {
                await OpenMenuByKeyboardCoreAsync(id, registeredHeader.Element!.MenuBarRegistrationId!.Value,
                    registeredHeader.Element.MenuBarAttachment!.Value, attempt, deadline).ConfigureAwait(false);
            }
            else
            {
                await ClickAsync(id, dialogToken, null, null, attempt, deadline, requireMenuHeader: true,
                    expectedMenuRegistrationId: registeredHeader.Element!.MenuBarRegistrationId,
                    expectedMenuAttachment: registeredHeader.Element.MenuBarAttachment).ConfigureAwait(false);
            }
            Update(attempt, step => step with { Phase = "wait for committed menu" });
            while (true)
            {
                (TestingObservation observation, bool actionProtocol) = await ReadNegotiatedMenuObservationAsync(attempt, deadline)
                    .ConfigureAwait(false);
                if (observation.Status == "ok" && observation.Menu is { } menu)
                {
                    if (!string.Equals(menu.HeaderId, id, StringComparison.Ordinal))
                        throw new InvalidOperationException("The opened menu belongs to a different header.");
                    if (menu.HeaderRegistrationId != registeredHeader.Element!.MenuBarRegistrationId ||
                        menu.HeaderAttachment != registeredHeader.Element.MenuBarAttachment)
                        throw new InvalidOperationException(
                            "The registered menu header was replaced during the opening operation.");
                    return ToPublicMenu(menu, actionProtocol)!;
                }
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }
        }, token);
    }

    internal Task ExpectFocusedAsync(string id, CancellationToken token) => ExpectFocusedAsync(id, null, token);

    internal Task ExpectFocusedAsync(string id, string? dialogToken, CancellationToken token) =>
        ExpectFocusedAsync(id, dialogToken, null, null, token);

    internal Task ExpectFocusedAsync(string id, string? dialogToken, string? dialogPart,
        string? dialogLabel, CancellationToken token) =>
        ExpectFocusedAsync(id, dialogToken, dialogPart, dialogLabel, anchoredPopupRootIdentity: null, token);

    internal Task ExpectFocusedAsync(string id, string? dialogToken, string? dialogPart,
        string? dialogLabel, long? anchoredPopupRootIdentity, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("expect focused", clean(id)),
            (attempt, deadline) => ExpectFocusedAsync(id, dialogToken, dialogPart, dialogLabel, attempt, deadline),
            token, anchoredPopupRootIdentity);

    private async Task ExpectFocusedAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "observe keyboard focus" });
        string? identity = null;
        while (true)
        {
            TestingRequest request = (attempt.ExactTarget is null
                ? ElementRequest(id!, dialogPart, dialogLabel)
                : new TestingRequest(id)) with { DialogPartIdentity = identity };
            TestingObservation latest = attempt.ExactTarget is null
                ? await ObserveAsync(request, attempt, token, dialogToken: dialogToken).ConfigureAwait(false)
                : await ObserveTargetAsync(request, attempt, token,
                    allowAmbiguous: true, allowStale: true, recordText: false,
                    allowComboBoxEditorKeyboard: attempt.ExactTarget?.ComboBoxOwner is not null).ConfigureAwait(false);
            if (attempt.ExactTarget is not null && latest.Status is ("missing" or "ambiguous" or "stale"))
                throw new InvalidOperationException(CleanControlStateDetail(latest.Detail) ??
                    "The inspected target changed before it received focus.");
            if (dialogPart is not null && latest.Status == "missing")
                throw new InvalidOperationException($"No dialog part matches '{dialogPart}'.");
            if (attempt.ExactTarget is not null && latest.Status == "ok" && latest.Element is null)
                throw new InvalidDataException("The host accepted exact-target focus observation without returning the current target.");
            if (latest is { Status: "ok", Element: { } element })
            {
                identity = CheckPartIdentity(dialogPart, identity, element);
                if (element.Visible && element.Focused) return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private Task<T> StartValueActionAsync<T>(GubbTestStep step, Func<ActionAttempt, CancellationToken, Task<T>> action,
        CancellationToken token, long? anchoredPopupRootIdentity = null, GubbTestExactTarget? exactTarget = null,
        TestingOwnedWindowScope? ownedWindowScope = null, string? ownedWindowHandoffRootId = null)
    {
        lock (InputGate)
        {
            if (_stopped) throw new InvalidOperationException("The Gubb.UiPilot script has ended.");
            if (UserCloseRequested) throw new InvalidOperationException("The in-script normal close is terminal; no further tester action is allowed.");
            if (_active is { IsCompleted: false }) throw new InvalidOperationException("Await each Gubb.UiPilot action before starting the next.");
            _actionFailure?.Throw();
            var attempt = new ActionAttempt(step, anchoredPopupRootIdentity, exactTarget?.Reference,
                ownedWindowScope: ownedWindowScope, ownedWindowHandoffRootId: ownedWindowHandoffRootId);
            _steps.Add(attempt);
            Task<T> task = StartResultActionAsync(attempt, action, token);
            _active = task;
            return task;
        }
    }

    private static void ThrowIfDialogMenuUnsupported(string? dialogToken)
    {
        if (dialogToken is not null)
            throw new NotSupportedException("Menu observation and menu actions are not supported inside scoped dialogs.");
    }

    private Task<T> StartResultActionAsync<T>(ActionAttempt attempt,
        Func<ActionAttempt, CancellationToken, Task<T>> action, CancellationToken token) => PerformActionAsync(attempt, action, token);

    private static GubbTestTextState ToPublicTextState(TestingTextState state)
    {
        if (state.Kind is not ("TextBox" or "TextEditor"))
            throw new InvalidDataException("The host returned an unsupported text-state control kind.");
        if (state.IsMasked)
        {
            if (state.Kind != "TextBox" || !state.TextOmitted || state.Text is not null || state.TextLength.HasValue ||
                state.CaretIndex.HasValue || state.SelectionStart.HasValue || state.SelectionLength.HasValue)
                throw new InvalidDataException("A masked text-state snapshot exposed text or UTF-16 positions.");
            return new GubbTestTextState(state.Kind, null, null, null, null, null, IsMasked: true, TextOmitted: true);
        }

        if (state.TextLength is not int length || length < 0 || state.CaretIndex is not int caret ||
            state.SelectionStart is not int selectionStart || state.SelectionLength is not int selectionLength ||
            caret < 0 || caret > length || selectionStart < 0 || selectionLength < 0 ||
            selectionStart > length - selectionLength)
            throw new InvalidDataException("The host returned invalid UTF-16 text-state positions.");
        if (state.TextOmitted)
        {
            if (state.Text is not null || length <= TestingProtocol.MaximumTextStateLength)
                throw new InvalidDataException("The host returned an invalid omitted-text state.");
        }
        else if (state.Text is not { } text || text.Length != length || length > TestingProtocol.MaximumTextStateLength)
            throw new InvalidDataException("The host returned an invalid full-text state.");

        return new GubbTestTextState(state.Kind, state.Text, length, caret, selectionStart, selectionLength,
            IsMasked: false, TextOmitted: state.TextOmitted);
    }

    private static GubbTestTabState ToPublicTabState(TestingTabState state)
    {
        if (state.Pages is null || state.Pages.Count > TestingProtocol.MaximumTabStatePageCount ||
            state.SelectedIndex is int selected && (uint)selected >= (uint)state.Pages.Count ||
            state.SelectedIndex is null && state.Pages.Count != 0)
            throw new InvalidDataException("The host returned an invalid TabView page count or selected index.");

        int textLength = 0;
        var pages = new GubbTestTabPage[state.Pages.Count];
        for (int index = 0; index < state.Pages.Count; index++)
        {
            TestingTabPage page = state.Pages[index];
            if (page is null || page.Index != index || page.Title is null)
                throw new InvalidDataException("The host returned invalid TabView page order or title data.");
            int idLength = page.Id?.Length ?? 0;
            if (page.Title.Length > TestingProtocol.MaximumTabStateTextLength - textLength ||
                idLength > TestingProtocol.MaximumTabStateTextLength - textLength - page.Title.Length)
                throw new InvalidDataException("The host returned TabView titles and page IDs over the UTF-16 observation limit.");
            textLength += page.Title.Length + idLength;
            pages[index] = new GubbTestTabPage(page.Index, page.Title, page.Id);
        }
        return new GubbTestTabState(state.SelectedIndex, Array.AsReadOnly(pages));
    }

    protected GubbTestDataGridState ToPublicDataGridState(string id, string windowId, TestingDataGridState state)
    {
        ValidateDataGridState(id, state);
        GubbTestDataGridCellLocator? Locator(TestingDataGridCellRef? cell) => cell is { } value
            ? ToLocator(id, windowId, value.Row, value.RowIdentity, value.Column, value.Header,
                state.GridIdentity, state.GridAttachment, state.RowGeneration) : null;
        return new GubbTestDataGridState(_dataGridSessionIdentity, windowId,
            state.GridIdentity, state.GridAttachment, state.RowGeneration,
            state.RowCount, state.Enabled, state.Visible, state.GridFocused, state.SelectedEditorFocused,
            Locator(state.SelectedCell), Locator(state.DraftCell), state.DraftText, state.DraftEditorFocused,
            state.DraftParked, state.ViewportLeft, state.ViewportTop, state.ViewportWidth, state.ViewportHeight,
            state.ViewportClipLeft, state.ViewportClipTop, state.ViewportClipWidth, state.ViewportClipHeight,
            state.HorizontalOffset, state.VerticalOffset,
            Array.AsReadOnly(state.Headers.Select(header => new GubbTestDataGridHeader(header.Index, header.Header,
                header.Enabled, header.Visible, ToPublicDataGridGeometry(header.Geometry))).ToArray()),
            Array.AsReadOnly(state.Cells.Select(cell => new GubbTestDataGridCell(cell.Row, cell.Column, cell.RowIdentity,
                cell.Header, cell.CommittedText, cell.ReadOnly, cell.RowEnabled, cell.ColumnEnabled, cell.Enabled,
                cell.Visible, cell.Focused, ToPublicDataGridGeometry(cell.Geometry))).ToArray()));
    }

    private static GubbTestDataGridGeometry? ToPublicDataGridGeometry(TestingDataGridGeometry? geometry) =>
        geometry is { } value ? new GubbTestDataGridGeometry(value.Left, value.Top, value.Width, value.Height,
            value.ClipLeft, value.ClipTop, value.ClipWidth, value.ClipHeight, value.HitX, value.HitY,
            value.ContentRevision, value.LayoutRevision, value.ElementAttachment) : null;

    private static void ValidateDataGridState(string id, TestingDataGridState state)
    {
        if (state.GridIdentity <= 0 || state.GridAttachment <= 0 || state.RowGeneration < 0 || state.RowCount < 0 ||
            state.Headers is null || state.Headers.Count is 0 or > TestingProtocol.MaximumDataGridColumns ||
            state.Cells is null || state.Cells.Count > TestingProtocol.MaximumDataGridCells ||
            !double.IsFinite(state.ViewportLeft) || !double.IsFinite(state.ViewportTop) ||
            !FiniteNonNegative(state.ViewportWidth) || !FiniteNonNegative(state.ViewportHeight) ||
            !double.IsFinite(state.ViewportClipLeft) || !double.IsFinite(state.ViewportClipTop) ||
            !FiniteNonNegative(state.ViewportClipWidth) || !FiniteNonNegative(state.ViewportClipHeight) ||
            !FiniteNonNegative(state.HorizontalOffset) || !FiniteNonNegative(state.VerticalOffset))
            throw new InvalidDataException("The host returned invalid DataGrid dimensions or limits.");
        int totalText = 0;
        for (int column = 0; column < state.Headers.Count; column++)
        {
            TestingDataGridHeader header = state.Headers[column];
            if (header is null || header.Index != column || header.Header is null ||
                header.Header.Length > TestingProtocol.MaximumDataGridTextLength ||
                !AddText(header.Header.Length, ref totalText))
                throw new InvalidDataException("The host returned invalid or overlong DataGrid headers.");
            ValidateGeometry(header.Geometry);
        }
        var identities = new HashSet<(int Row, int Column)>();
        foreach (TestingDataGridCell cell in state.Cells)
        {
            if (cell is null || (uint)cell.Row >= (uint)state.RowCount || (uint)cell.Column >= (uint)state.Headers.Count ||
                cell.RowIdentity <= 0 || cell.Header != state.Headers[cell.Column].Header || cell.CommittedText is null ||
                cell.CommittedText.Length > TestingProtocol.MaximumDataGridTextLength ||
                !AddText(cell.CommittedText.Length, ref totalText) || !identities.Add((cell.Row, cell.Column)))
                throw new InvalidDataException("The host returned an invalid or overlong DataGrid cell snapshot.");
            ValidateGeometry(cell.Geometry);
        }
        ValidateCellRef(state.SelectedCell);
        ValidateCellRef(state.DraftCell);
        if (state.DraftCell is null && (state.DraftText is not null || state.DraftEditorFocused || state.DraftParked) ||
            state.DraftCell is not null && state.DraftText is null ||
            state.DraftText is { } draft && (draft.Length > TestingProtocol.MaximumDataGridTextLength || !AddText(draft.Length, ref totalText)) ||
            totalText > TestingProtocol.MaximumDataGridTotalTextLength)
            throw new InvalidDataException("The host returned invalid or overlong DataGrid draft state.");

        void ValidateCellRef(TestingDataGridCellRef? cell)
        {
            if (cell is { } value && ((uint)value.Row >= (uint)state.RowCount ||
                (uint)value.Column >= (uint)state.Headers.Count || value.RowIdentity <= 0 ||
                value.Header != state.Headers[value.Column].Header))
                throw new InvalidDataException("The host returned a DataGrid cell reference outside the current grid.");
        }

        static bool AddText(int length, ref int total) =>
            length <= TestingProtocol.MaximumDataGridTotalTextLength - total && (total += length) >= 0;

        static bool FiniteNonNegative(double value) => double.IsFinite(value) && value >= 0;

        static void ValidateGeometry(TestingDataGridGeometry? geometry)
        {
            if (geometry is not { } value) return;
            if (!double.IsFinite(value.Left) || !double.IsFinite(value.Top) || !FiniteNonNegative(value.Width) ||
                !FiniteNonNegative(value.Height) || !double.IsFinite(value.ClipLeft) || !double.IsFinite(value.ClipTop) ||
                !FiniteNonNegative(value.ClipWidth) || !FiniteNonNegative(value.ClipHeight) ||
                value.HitX is double x && (!double.IsFinite(x) || x < value.ClipLeft || x >= value.ClipLeft + value.ClipWidth) ||
                value.HitY is double y && (!double.IsFinite(y) || y < value.ClipTop || y >= value.ClipTop + value.ClipHeight) ||
                value.HitX.HasValue != value.HitY.HasValue || value.ContentRevision < 0 ||
                value.LayoutRevision < 0 || value.ElementAttachment <= 0)
                throw new InvalidDataException("The host returned invalid DataGrid geometry.");
        }
    }

    protected async Task<TestingObservation> ReadMenuObservationAsync(ActionAttempt? attempt, CancellationToken token,
        string? dialogToken = null)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest { MenuProtocol = "gubb-menu-v1" }, attempt, token,
            dialogToken: dialogToken)
            .ConfigureAwait(false);
        if (observation.MenuProtocol != "gubb-menu-v1")
            throw new NotSupportedException("The application host does not support the required menu observation protocol.");
        ValidateMenuObservation(observation);
        if (observation.Status == "not-ready") return observation;
        if (observation.Status != "ok" || observation.Window is null)
            throw new InvalidOperationException($"Menu observation returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
        return observation;
    }

    private async Task<(TestingObservation Observation, bool ActionProtocol)> ReadNegotiatedMenuObservationAsync(
        ActionAttempt? attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2 }, attempt, token)
            .ConfigureAwait(false);
        if (observation.MenuProtocol == TestingProtocol.MenuV2)
        {
            ValidateMenuObservation(observation, requirePaneIdentity: true);
            if (observation.Status == "not-ready") return (observation, true);
            if (observation.Status == "ok" && observation.Window is not null) return (observation, true);
            if (observation.Status != "unsupported")
                throw new InvalidOperationException($"Menu observation returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
        }
        observation = await ReadMenuObservationAsync(attempt, token).ConfigureAwait(false);
        return (observation, false);
    }

    private static void ValidateMenuObservation(TestingObservation observation, bool requirePaneIdentity = false)
    {
        if (observation.Menu is not { } menu) return;
        if (menu.SessionVersion <= 0 || menu.OperationSerial <= 0 || menu.Rows.Count > 256 ||
            menu.HeaderId is { Length: > 256 } || menu.HeaderId is not null &&
                (menu.HeaderRegistrationId is null or <= 0 || menu.HeaderAttachment is null or < 0) ||
            menu.HeaderId is null && (menu.HeaderRegistrationId is not null || menu.HeaderAttachment is not null))
            throw new InvalidDataException("The menu snapshot identity or row count is out of range.");
        int labelLength = 0;
        var seenRows = new HashSet<(int Level, int Index)>();
        foreach (TestingMenuRow row in menu.Rows)
        {
            if (row.Label is null || row.Label.Length > 512 || row.Level is < 0 or > 1 || row.Index < 0 ||
                row.Kind is not ("action" or "submenu" or "separator") || !seenRows.Add((row.Level, row.Index)))
                throw new InvalidDataException("The menu snapshot contains an invalid row.");
            if (requirePaneIdentity && (row.PaneGeneration is null || row.PaneOpenerIndex is null ||
                row.Level == 0 && (row.PaneGeneration != menu.SessionVersion || row.PaneOpenerIndex != -1) ||
                row.Level == 1 && (!menu.HasOpenSubmenu || row.PaneGeneration != menu.ChildGeneration ||
                    row.PaneOpenerIndex != menu.ChildOpenerIndex)))
                throw new InvalidDataException("The v2 menu snapshot contains an invalid popup pane identity.");
            labelLength += row.Label.Length;
            if (labelLength > 2500) throw new InvalidDataException("The menu snapshot text exceeds the observation limit.");
        }
        if (requirePaneIdentity && menu.HasOpenSubmenu != (menu.ChildOpenerIndex is not null))
            throw new InvalidDataException("The v2 menu snapshot child pane path is incomplete.");
    }

    private static GubbTestMenuSnapshot? ToPublicMenu(TestingMenuSnapshot? menu, bool actionable) => menu is null ? null :
        new GubbTestMenuSnapshot(menu.HeaderId, menu.HasOpenSubmenu,
            Array.AsReadOnly(menu.Rows.Select(row => new GubbTestMenuRow(row.Index, row.Level, row.Label, row.Kind,
                row.Enabled, row.Checked, row.Selected)
            {
                ActionTarget = actionable && menu.HeaderId is { } header && menu.HeaderRegistrationId is { } registration &&
                    menu.HeaderAttachment is { } attachment && row.PaneGeneration is { } generation &&
                    row.PaneOpenerIndex is { } opener
                        ? new TestingMenuActionTarget(header, menu.SessionVersion, menu.OperationSerial, registration,
                            attachment, row.Level, row.Index, row.Label, row.Kind, generation, opener,
                            menu.ChildGeneration, menu.ChildOpenerIndex, menu.HasOpenSubmenu, null, null, null)
                        : null
            }).ToArray())) { ObservedMenu = actionable ? menu : null };

    protected static bool MatchesMenuIdentity(TestingMenuSnapshot? current, TestingMenuSnapshot expected) => current is not null &&
        current.HeaderId == expected.HeaderId && current.SessionVersion == expected.SessionVersion &&
        current.OperationSerial == expected.OperationSerial && current.HeaderRegistrationId == expected.HeaderRegistrationId &&
        current.HeaderAttachment == expected.HeaderAttachment;

    protected static bool HasHeaderlessMenuAction(TestingMenuSnapshot? current, TestingMenuSnapshot expected,
        string exactLabel, bool requireSelected)
    {
        if (!MatchesMenuIdentity(current, expected) || current is not
            { HeaderId: null, HasOpenSubmenu: false, EscapeAdmission: true } ||
            current.ChildGeneration != expected.ChildGeneration || current.ChildOpenerIndex != expected.ChildOpenerIndex)
            return false;

        TestingMenuRow[] rows = current.Rows.Where(row => row.Level == 0 && row.Label == exactLabel).ToArray();
        return rows.Length == 1 && rows[0] is { Kind: "action", Enabled: true } row &&
            row.Selected == requireSelected;
    }

    protected static bool IsLayoutWait(TestingObservation observation) =>
        observation.Status == "not-ready" && observation.LayoutWaitAllowed == true;

    protected async Task<TestingObservation> ReadCompanionAsync(string title, string? windowId,
        CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ExchangeAsync(new TestingRequest
            {
                Companion = new TestingCompanionRequest(title, windowId)
            }, token).ConfigureAwait(false);
            if (observation.Status != "not-ready")
                return observation;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected static bool IsInitialLayoutWait(TestingObservation observation, long? anchoredPopupRootIdentity) =>
        observation == new TestingObservation("not-ready", Detail: observation.Detail)
        {
            LayoutWaitAllowed = true,
            AnchoredPopupRootIdentity = anchoredPopupRootIdentity
        };

    internal void VerifyScriptComplete()
    {
        lock (InputGate)
        {
            _stopped = true;
            if (_active is { IsCompleted: false })
                throw new InvalidOperationException("The script returned before its active Gubb.UiPilot action completed.");
            _actionFailure?.Throw();
        }
    }

    internal Task? Stop(bool preserveCurrentDialogBinding = false)
    {
        lock (InputGate)
        {
            _stopped = true;
            if (!preserveCurrentDialogBinding && _dialogBinding is { } binding)
            {
                _dialogBinding = null;
                OnDialogRetired(binding.Token);
            }
            return _active;
        }
    }

    internal IReadOnlyList<GubbTestStep> Steps()
    {
        lock (InputGate) return _steps.Select(attempt => attempt.Step).ToList().AsReadOnly();
    }

    private protected Task StartActionAsync(GubbTestStep step, Func<ActionAttempt, CancellationToken, Task> action,
        CancellationToken token, long? anchoredPopupRootIdentity = null, GubbTestExactTarget? exactTarget = null,
        string? requestedRegionKey = null, TestingOwnedWindowScope? ownedWindowScope = null,
        string? ownedWindowHandoffRootId = null, bool ownedWindowOwnerTarget = false)
    {
        lock (InputGate)
        {
            if (_stopped) throw new InvalidOperationException("The Gubb.UiPilot script has ended.");
            if (UserCloseRequested) throw new InvalidOperationException("The in-script normal close is terminal; no further tester action is allowed.");
            if (_active is { IsCompleted: false }) throw new InvalidOperationException("Await each Gubb.UiPilot action before starting the next.");
            _actionFailure?.Throw();
            var attempt = new ActionAttempt(step, anchoredPopupRootIdentity, exactTarget?.Reference,
                requestedRegionKey, ownedWindowScope, ownedWindowHandoffRootId, ownedWindowOwnerTarget);
            _steps.Add(attempt);
            return _active = PerformActionAsync(attempt, action, token);
        }
    }

    private async Task PerformActionAsync(ActionAttempt attempt, Func<ActionAttempt, CancellationToken, Task> action, CancellationToken token)
    {
        await PerformActionAsync(attempt, async (current, deadline) =>
        {
            await action(current, deadline).ConfigureAwait(false);
            return true;
        }, token).ConfigureAwait(false);
    }

    private async Task<T> PerformActionAsync<T>(ActionAttempt attempt,
        Func<ActionAttempt, CancellationToken, Task<T>> action, CancellationToken token)
    {
        using var timeout = new CancellationTokenSource(actionTimeout);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token, timeout.Token);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            T result = await action(attempt, deadline.Token).ConfigureAwait(false);
            Update(attempt, step => step with { Phase = "complete" });
            return result;
        }
        catch (Exception error)
        {
            Exception failure = error;
            lock (InputGate)
            {
                GubbTestStep step = attempt.Step;
                if (error is OperationCanceledException && timeout.IsCancellationRequested && !token.IsCancellationRequested &&
                    !lifetime.IsCancellationRequested)
                {
                    string detail = attempt.LastObservationDetail is { } lastDetail
                        ? $" Last host observation detail: {lastDetail}"
                        : string.Empty;
                    failure = new TimeoutException(
                        $"Action '{step.Action}' for '{step.Locator}' timed out during {step.Phase} " +
                        $"(last status {step.Status ?? "unavailable"}).{detail}", error);
                }
                attempt.Step = step with { Error = clean(failure.Message) };
                _actionFailure = ExceptionDispatchInfo.Capture(failure);
            }
            if (ReferenceEquals(error, failure)) throw;
            throw failure;
        }
    }

    protected abstract Task ClickAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null);
    protected virtual Task ClickPromptActionCoreAsync(GubbTestPromptAction action,
        ActionAttempt attempt, CancellationToken token) =>
        Task.FromException(new NotSupportedException("In-client prompt action input is currently supported only on Win32."));
    protected virtual Task<double> WheelElementCoreAsync(string id, GubbTestWheelAxis axis, int amount,
        ActionAttempt attempt, CancellationToken token) =>
        Task.FromException<double>(new NotSupportedException("Element wheel input is not supported by this test session."));
    protected abstract Task WheelDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestDataGridWheelAxis axis, int detents, ActionAttempt attempt, CancellationToken token);
    protected abstract Task DoubleClickDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token);
    protected virtual Task ClickTreeViewLeafCoreAsync(GubbTestTreeViewLeafLocator locator,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Exact TreeView leaf input is currently supported only by the Win32 test driver.");
    protected virtual Task ClickListBoxRowCoreAsync(GubbTestListBoxRowLocator locator,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Exact ListBox occurrence input is currently supported only by the Win32 test driver.");
    protected abstract Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell,
        string text, ActionAttempt attempt, CancellationToken token);
    protected abstract Task PressAsync(GubbTestKey key, ushort code, string? dialogToken, ActionAttempt attempt,
        CancellationToken token, Action? beforeDelivery = null);
    protected virtual Task HoldKeyCoreAsync(GubbTestKey key, TimeSpan duration, string? dialogToken,
        ActionAttempt attempt, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Held key input is currently supported only by the native Wayland test driver."));
    protected virtual Task HoldShiftRightCoreAsync(TimeSpan duration, ActionAttempt attempt, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Held Shift+Right input is currently supported only by the native Wayland test driver."));
    protected virtual Task<GubbTestAnchoredPopupScope> HoldKeyIntoAnchoredPopupCoreAsync(GubbTestKey key,
        TimeSpan duration, string focusedElementId, ActionAttempt attempt, CancellationToken token) =>
        Task.FromException<GubbTestAnchoredPopupScope>(
            new NotSupportedException("Held-key anchored popup input is currently supported only by the native Wayland test driver."));
    protected virtual Task PressValueControlKeyCoreAsync(string id, string kind, GubbTestKey key,
        GubbTestControlState expected, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Selected Slider and NumericUpDown arrow input is currently supported only on Win32.");
    protected virtual Task DragSliderToCoreAsync(string id, GubbTestControlState expected, TestingSliderActionTarget target,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Verified Slider thumb dragging is currently supported only on Win32.");
    protected virtual Task<GubbTestListViewResizeResult> ResizeListViewFirstColumnCoreAsync(string id, GubbTestControlState expected,
        TestingListViewResizeTarget target, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Verified ListView first-column divider input is currently supported only on Win32.");
    protected virtual Task<GubbTestSplitContainerState> ResizeSplitContainerDividerCoreAsync(string id,
        GubbTestControlState expected, long identity, long attachment, double targetFirstSize,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Verified SplitContainer divider input is currently supported only on Win32.");
    protected abstract Task PressChordAsync(GubbTestChord chord, string? dialogToken, ActionAttempt attempt, CancellationToken token);
    protected abstract Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token);
    protected abstract Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel,
        int detents, ActionAttempt attempt, CancellationToken token);
    protected abstract Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken, ActionAttempt attempt, CancellationToken token);
    protected virtual Task OpenMenuByKeyboardCoreAsync(string headerId, long registrationId, long attachment,
        ActionAttempt attempt, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Authenticated menu-bar keyboard opening is not supported by this test session."));
    protected virtual Task PressMenuKeyCoreAsync(TestingMenuSnapshot expected, GubbTestKey key, string exactRowLabel,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Headerless menu keyboard confirmation is not supported by this test session.");
    protected abstract Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor, int detents,
        ActionAttempt attempt, CancellationToken token);
    protected abstract Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId, string? exactLabel,
        GubbTestMenuRow? row, ActionAttempt attempt, CancellationToken token);
    protected abstract Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token);
    protected abstract void ObserveWindow(TestingRequest request, TestingObservation observation);

    protected async Task<TestingObservation> ResolveClickAsync(string? id, ActionAttempt attempt, CancellationToken token,
        string? dialogToken = null, string? dialogPart = null, string? dialogLabel = null,
        GubbTestDataGridCellLocator? dataGridCell = null, GubbTestListBoxRowLocator? listBoxRow = null,
        bool armWin32HeaderPointerRouteTrace = false,
        GubbTestPromptAction? expectedPrompt = null)
    {
        Update(attempt, step => step with { Phase = "locate click target" });
        TestingObservation found;
        string? identity = expectedPrompt?.Identity;
        while (true)
        {
            TestingRequest request = (attempt.ExactTarget is null
                ? ElementRequest(id!, dialogPart, dialogLabel, identity, expectedPrompt?.ActionId)
                : new TestingRequest(id)) with { DialogPartIdentity = identity };
            if (armWin32HeaderPointerRouteTrace)
                request = request with
                {
                    Win32HeaderPointerRouteTraceProtocol = TestingProtocol.Win32HeaderPointerRouteTraceProtocolName,
                    Win32HeaderPointerRouteTraceAction = "arm"
                };
            if (dataGridCell is not null)
            {
                request = request with
                {
                    DataGridProtocol = TestingProtocol.DataGridProtocolName,
                    DataGridActionTarget = new TestingDataGridActionTarget(dataGridCell.GridIdentity,
                        dataGridCell.GridAttachment, dataGridCell.RowGeneration, dataGridCell.RowIdentity,
                        dataGridCell.Column, dataGridCell.Header)
                };
            }
            if (listBoxRow is not null)
                request = request with
                {
                    ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
                    ListBoxTarget = listBoxRow.Target
                };
            bool allowStale = dataGridCell is not null || listBoxRow is not null || dialogPart == "PromptAction" ||
                attempt.ExactTarget is not null;
            found = attempt.ExactTarget is null
                ? await ObserveAsync(request, attempt, token, allowStale: allowStale,
                    dialogToken: dialogToken).ConfigureAwait(false)
                : await ObserveTargetAsync(request, attempt, token, allowStale: allowStale,
                    allowUnsupported: attempt.RequestedRegionKey is not null,
                    allowAmbiguous: true, allowBlocked: attempt.RequestedRegionKey is not null,
                    allowUnavailable: attempt.RequestedRegionKey is not null,
                    dialogToken: dialogToken).ConfigureAwait(false);
            if (attempt.RequestedRegionKey is { } requestedRegionKey)
                ThrowIfRegionResolutionRefused(found, requestedRegionKey);
            if (attempt.ExactTarget is not null && found.Status is ("stale" or "missing" or "ambiguous"))
                throw new InvalidOperationException(CleanControlStateDetail(found.Detail) ??
                    "The inspected target changed or is ambiguous; no native input was sent.");
            if (listBoxRow is not null && found.Status is "stale" or "missing")
                throw new InvalidOperationException($"The exact ListBox occurrence is {found.Status}; no native input was sent.");
            if (listBoxRow is not null && found.Status != "not-ready" &&
                found.ListBoxProtocol != TestingProtocol.ListBoxProtocolName)
                throw new InvalidDataException("The host omitted or changed the ListBox occurrence protocol.");
            if (found.Status == "stale" && dialogPart == "PromptAction")
                throw new InvalidOperationException("The observed in-client prompt action is stale; no click was sent.");
            if (dialogToken is null && found.Window is { InputBlocked: true } &&
                !(dialogPart == "PickerOverwriteAction" && found.Element?.PickerPromptActionCandidate == true) &&
                !(dialogPart == "PromptAction" && found.Element?.PromptActionCandidate == true))
                throw new InvalidOperationException("An active input owner or overlay blocked the ordinary click route.");
            if (dataGridCell is not null && found.Status != "not-ready")
            {
                if (found.Window is not { } ownerWindow || ownerWindow.Id != dataGridCell.WindowId)
                    throw new InvalidOperationException("The DataGrid cell locator belongs to a different or replaced window; no native input was sent.");
                if (found.DataGridProtocol != TestingProtocol.DataGridProtocolName)
                    throw new InvalidDataException("The host omitted or changed the exact DataGrid action identity.");
                if (found.Status == "stale")
                    throw StaleDataGridAction(dataGridCell.GridId, found.Detail);
                if (found.Status == "missing")
                    throw MissingDataGridAction(dataGridCell.GridId);
                if (found.DataGrid?.Action is not { } cellAction || cellAction.GridIdentity != dataGridCell.GridIdentity ||
                    cellAction.GridAttachment != dataGridCell.GridAttachment || cellAction.RowGeneration != dataGridCell.RowGeneration ||
                    cellAction.RowIdentity != dataGridCell.RowIdentity || cellAction.Column != dataGridCell.Column ||
                    cellAction.Header != dataGridCell.Header)
                    throw new InvalidDataException("The host omitted or changed the exact DataGrid action identity.");
                if (cellAction.Admitted) ValidateDataGridAction(id ?? throw new InvalidDataException(
                    "A DataGrid cell request requires its exact grid ID."), dataGridCell, found, cellAction);
                else if (found.Status == "ok")
                    throw new InvalidOperationException("The resolved DataGrid cell is not currently visible and hittable; no native input was sent.");
            }
            if (dialogPart is not null)
            {
                if (found.Status == "missing")
                    throw new InvalidOperationException($"No visible dialog part matches '{dialogPart}'.");
                if (found.Window is { InputBlocked: true } &&
                    !(dialogPart == "PickerOverwriteAction" && found.Element?.PickerPromptActionCandidate == true) &&
                    !(dialogPart == "PromptAction" && found.Element?.PromptActionCandidate == true))
                    throw new InvalidOperationException("The scoped dialog has an active modal, capture, gesture, or native input blocker.");
                if (found is { Status: "ok", Element: { Visible: false } })
                    throw new InvalidOperationException($"Dialog part '{dialogPart}' is not visible.");
                if (found is { Status: "ok", Element: { Enabled: false } })
                    throw new InvalidOperationException($"Dialog part '{dialogPart}' is disabled.");
                if (found is { Status: "ok", Element: { } part })
                    identity = CheckPartIdentity(dialogPart, identity, part);
            }
            if (found is { Status: "ok", Window: not null, Element: { Enabled: true, Visible: true, HitX: not null, HitY: not null } }) break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        return found;
    }

    private void ThrowIfRegionResolutionRefused(TestingObservation observation, string key)
    {
        string? detail = CleanControlStateDetail(observation.Detail);
        switch (observation.Status)
        {
            case "missing":
            case "ambiguous":
            case "stale":
                throw new InvalidOperationException(detail ??
                    $"Control region '{clean(key)}' is {observation.Status}; no native input was sent.");
            case "unavailable":
                throw new InvalidOperationException(detail ??
                    $"Control region '{clean(key)}' is not currently available; no native input was sent.");
            case "unsupported":
                throw new NotSupportedException(detail ??
                    $"The selected control does not support region '{clean(key)}'.");
            case "blocked":
                throw new InvalidOperationException(detail ??
                    $"Control region '{clean(key)}' is blocked; no native input was sent.");
        }
    }

    private const int MaximumDataGridStaleDetailLength = 512;

    private InvalidOperationException StaleDataGridAction(string id, string? detail)
    {
        string? boundedDetail = CleanNullable(detail);
        if (boundedDetail is { Length: > MaximumDataGridStaleDetailLength })
            boundedDetail = boundedDetail[..MaximumDataGridStaleDetailLength];
        string reason = string.IsNullOrWhiteSpace(boundedDetail)
            ? "The host reports that the requested cell is no longer current."
            : boundedDetail;
        return new InvalidOperationException($"The requested DataGrid cell for grid '{clean(id)}' is stale. {reason} Resolve the current grid and cell, then rerun the script; this action failure ends the session.");
    }

    private InvalidOperationException MissingDataGridAction(string id) =>
        new($"The requested DataGrid cell for grid '{clean(id)}' is missing. Resolve the current grid and cell, then rerun the script; this action failure ends the session.");

    private static void ValidateDataGridAction(string id, GubbTestDataGridCellLocator target,
        TestingObservation observation, TestingDataGridActionAdmission action)
    {
        if (action.Status != "ok" || observation.Window is not { InputBlocked: false } ||
            observation.Element is not { } element || element.Id != id || element.Kind != "DataGrid" ||
            !element.Enabled || !element.Visible || observation.DataGrid is not { } grid ||
            grid.GridIdentity != target.GridIdentity || grid.GridAttachment != target.GridAttachment ||
            grid.RowGeneration != target.RowGeneration || action.Geometry is not { } geometry ||
            geometry.HitX is not double hitX || geometry.HitY is not double hitY ||
            !double.IsFinite(hitX) || !double.IsFinite(hitY) || geometry.Width <= 0 || geometry.Height <= 0 ||
            geometry.ClipWidth <= 0 || geometry.ClipHeight <= 0 || hitX < geometry.ClipLeft ||
            hitX >= geometry.ClipLeft + geometry.ClipWidth || hitY < geometry.ClipTop ||
            hitY >= geometry.ClipTop + geometry.ClipHeight || element.HitX != hitX || element.HitY != hitY ||
            element.Left != geometry.Left || element.Top != geometry.Top || element.Width != geometry.Width ||
            element.Height != geometry.Height || action.EditorAttachment != geometry.ElementAttachment ||
            action.ContentRevision != geometry.ContentRevision || action.LayoutRevision != geometry.LayoutRevision ||
            observation.Window.Revision != geometry.LayoutRevision)
            throw new InvalidDataException("The host returned an incomplete or out-of-bounds DataGrid hit admission.");
        TestingDataGridCell? cell = grid.Cells.FirstOrDefault(candidate => candidate.RowIdentity == target.RowIdentity &&
            candidate.Column == target.Column && candidate.Row == action.Row);
        if (cell is null || !cell.Enabled || !cell.Visible || cell.Geometry != geometry)
            throw new InvalidDataException("The DataGrid action does not match its requested enabled cell snapshot.");
    }

    private async Task ExpectTextAsync(string id, string expected, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "observe expected text" });
        string? identity = null;
        while (true)
        {
            TestingRequest request = ElementRequest(id, dialogPart, dialogLabel) with { DialogPartIdentity = identity };
            TestingObservation latest = await ObserveAsync(request, attempt, token,
                dialogToken: dialogToken).ConfigureAwait(false);
            if (dialogPart is not null && latest.Status == "missing")
                throw new InvalidOperationException($"No dialog part matches '{dialogPart}'.");
            if (latest is { Status: "ok", Element: { } element })
            {
                identity = CheckPartIdentity(dialogPart, identity, element);
                if (!element.TextSupported) throw new InvalidOperationException($"Element '{clean(id)}' does not expose a text value.");
                if (element.Visible && string.Equals(element.Text, expected, StringComparison.Ordinal)) return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected async Task EnsureForegroundAsync(nint window, uint processId, ActionAttempt attempt, CancellationToken token,
        nint ownerWindow = 0, bool allowOwnedWindowHandoff = false,
        nint ownedWindowChild = 0, nint ownedWindowOwner = 0)
    {
        Update(attempt, step => step with { Phase = "verify foreground child window" });
        bool? activationRequestAccepted = null;
        bool inputAlreadyStarted;
        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            if (_stopped) throw new InvalidOperationException("The Gubb.UiPilot script has ended.");
            inputAlreadyStarted = _inputStarted;
            if (!inputAlreadyStarted && !_activationAttempted)
            {
                _activationAttempted = true;
                activationRequestAccepted = Win32TestDesktop.TryActivate(window, processId, ownerWindow);
            }
        }
        if (inputAlreadyStarted)
        {
            if (!allowOwnedWindowHandoff || ownedWindowChild == 0 || ownedWindowOwner == 0 ||
                attempt.OwnedWindowScope is null)
            {
                Win32TestDesktop.VerifyForeground(window, processId, ownerWindow);
                return;
            }

            Win32TestDesktop.VerifyOwnedChildWindow(ownedWindowChild, ownedWindowOwner, processId);
            bool targetIsOwnedChild = window == ownedWindowChild;
            bool targetIsOwner = window == ownedWindowOwner;
            if (!targetIsOwnedChild && !targetIsOwner)
                throw new InvalidOperationException("The click target is outside the pinned owned-window pair.");

            bool IsTargetForeground() => Win32TestDesktop.IsForeground(window, processId,
                targetIsOwnedChild ? ownedWindowOwner : 0);
            bool IsCounterpartForeground() => targetIsOwnedChild
                ? Win32TestDesktop.IsForeground(ownedWindowOwner, processId)
                : Win32TestDesktop.IsForeground(ownedWindowChild, processId, ownedWindowOwner);
            if (IsTargetForeground()) return;
            if (!IsCounterpartForeground())
                Win32TestDesktop.VerifyForeground(window, processId,
                    targetIsOwnedChild ? ownedWindowOwner : 0);

            bool activationAccepted = Win32TestDesktop.TryActivate(window, processId,
                targetIsOwnedChild ? ownedWindowOwner : 0);
            if (!activationAccepted)
                throw new InvalidOperationException("Win32 refused foreground handoff between the authenticated owner and selected owned window.");
            while (!IsTargetForeground())
            {
                if (!IsCounterpartForeground())
                    throw new InvalidOperationException("Foreground left the authenticated owner and selected owned window during handoff.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }
            return;
        }
        if (activationRequestAccepted is { } requestAccepted)
        {
            Update(attempt, step => step with
            {
                Phase = requestAccepted
                    ? "wait for foreground after accepted activation request"
                    : "initial foreground activation request refused"
            });
            if (!requestAccepted)
                await OnInitialForegroundActivationFailedAsync(window, processId, attempt, token, ownerWindow)
                    .ConfigureAwait(false);
        }
        while (!Win32TestDesktop.IsForeground(window, processId, ownerWindow))
        {
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected virtual Task OnInitialForegroundActivationFailedAsync(nint window, uint processId,
        ActionAttempt attempt, CancellationToken token, nint ownerWindow) => Task.CompletedTask;

    protected async Task<TestingObservation> ObserveAsync(TestingRequest request, ActionAttempt? attempt,
        CancellationToken token, bool allowUnsupported = false, bool recordText = true,
        bool allowAmbiguous = false, bool allowOverflow = false, bool allowStale = false, string? dialogToken = null,
        bool allowBlocked = false, bool allowClosed = false, int? maximumErrorDetailLength = null,
        bool allowVerifiedRetiredDialog = false, bool allowVerifiedRetiredPopup = false,
        bool allowUnavailable = false)
    {
        if (request.DialogPart is not null && dialogToken is null && request.DialogPart != "PromptAction" ||
            request.DialogPart == "PromptAction" && dialogToken is not null ||
            request.DialogActionId is not null && request.DialogPart != "PromptAction" ||
            request.DialogPartIdentity is not null && request.DialogPart is null ||
            request.DialogPart is null && request.DialogLabel is not null)
            throw new InvalidOperationException("Generated dialog parts require a scoped token and a complete locator.");
        if (attempt?.AnchoredPopupRootIdentity is long anchoredPopupRootIdentity)
        {
            if (request.AnchoredPopupRootIdentity is { } requestedRoot && requestedRoot != anchoredPopupRootIdentity)
                throw new InvalidOperationException("The requested anchored popup scope changed during this action.");
            request = request with { AnchoredPopupRootIdentity = anchoredPopupRootIdentity };
        }
        if (dialogToken is not null) request = request with { DialogToken = dialogToken };
        if (attempt?.OwnedWindowScope is { } ownedScope)
        {
            if (dialogToken is not null || request.AnchoredPopupRootIdentity is not null || request.OwnedWindow is not null)
                throw new InvalidOperationException("Owned-window actions cannot be combined with a dialog or anchored-popup scope.");
            request = request with
            {
                OwnedWindow = new TestingOwnedWindowRequest(attempt.OwnedWindowOwnerTarget ? "owner" : "scope",
                    ownedScope.RootId, ownedScope.RootIdentity,
                    ownedScope.RootAttachment, ownedScope.WindowId, ownedScope.Handle, ownedScope.SurfaceId,
                    ownedScope.OwnerHandle, ownedScope.OwnerSurfaceId)
            };
        }
        token.ThrowIfCancellationRequested();
        TestingObservation observation;
        while (true)
        {
            observation = await ExchangeAsync(request, token).ConfigureAwait(false);
            if (request.OwnedWindow is null || dialogToken is not null ||
                request.PerformanceCaptureOperation is not null || !IsLayoutWait(observation))
                break;

            if (attempt is not null)
                Update(attempt, step => step with { Phase = "wait for owned-window layout" });
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        if (attempt?.OwnedWindowScope is not null && observation.Status == "ok" && observation.OwnedWindow is null)
            throw new InvalidDataException("The host omitted the pinned owned-window scope from its observation.");
        ValidateAnchoredPopupScope(request, observation);
        if (attempt is not null)
        {
            string? observationDetail = CleanControlStateDetail(observation.Detail);
            lock (InputGate)
            {
                attempt.Step = attempt.Step with { Status = clean(observation.Status) };
                attempt.LastObservationDetail = observationDetail;
            }
        }
        if (dialogToken is not null)
        {
            if (observation.DialogProtocol != "gubb-dialog-v1")
                throw new NotSupportedException("The application host does not support dialog protocol 'gubb-dialog-v1'.");
            bool verifiedRetiredDialog = observation.Status == "retired" && allowVerifiedRetiredDialog && request.AfterInputSequence.HasValue &&
                observation.DialogToken == dialogToken && observation.DialogRole is { } retiredRole &&
                MatchesDialogRole(dialogToken, retiredRole) && observation.Wayland?.Input is { Status: "ok" };
            if ((observation.Status is "stale" or "retired") && !verifiedRetiredDialog)
            {
                bool hasToken = observation.DialogToken is not null;
                bool hasRole = observation.DialogRole is not null;
                if (!hasToken && !hasRole)
                    throw new InvalidOperationException($"The scoped dialog is {clean(observation.Status)}. {CleanNullable(observation.Detail)}");

                if (hasToken && hasRole && observation.Status == "stale" && request.DialogPart is not null &&
                    observation.DialogToken == dialogToken && MatchesDialogRole(dialogToken, observation.DialogRole))
                {
                    throw new InvalidOperationException(
                        $"The generated dialog part '{clean(request.DialogPart)}' is stale. {CleanNullable(observation.Detail)}");
                }

                throw new InvalidOperationException("The scoped dialog protocol or token changed before observation completed.");
            }
            if (observation.DialogToken != dialogToken || !MatchesDialogRole(dialogToken, observation.DialogRole))
                throw new InvalidOperationException("The scoped dialog protocol or token changed before observation completed.");
        }
        if (observation.Status == "retired-popup")
        {
            bool hasHostInputReceipts = observation.Window?.Host switch
            {
                "Wayland" => observation.Wayland?.Input is { Status: "ok" },
                "X11" => observation.X11?.Input is { Status: "ok" },
                _ => false
            };
            if (!allowVerifiedRetiredPopup || request.AnchoredPopupRootIdentity is not > 0 || request.Id is not null ||
                request.AfterInputSequence is null || observation.Window is null || !hasHostInputReceipts)
                throw new InvalidOperationException("The anchored popup retirement receipt was not authorised for this observation.");
        }
        if (attempt is not null)
        {
            if (observation.Element is { } element)
            {
                if (element.Id != request.Id) throw new InvalidOperationException("The observation returned a different element ID.");
                Update(attempt, step => step with
                {
                    ElementKind = CleanNullable(element.Kind), ElementScope = CleanNullable(element.Scope),
                    ElementVisible = element.Visible, ElementEnabled = element.Enabled, ElementFocused = element.Focused,
                    ObservedText = recordText ? CleanNullable(element.Text) : null, TargetLeft = element.Left, TargetTop = element.Top,
                    TargetWidth = element.Width, TargetHeight = element.Height
                });
            }
        }

        ObserveWindow(request, observation);
        if (observation.Status is "not-ready" or "missing" ||
            allowUnsupported && observation.Status == "unsupported" ||
            allowAmbiguous && observation.Status == "ambiguous" || allowOverflow && observation.Status == "overflow" ||
            allowStale && observation.Status == "stale" || allowBlocked && observation.Status == "blocked" ||
            allowUnavailable && observation.Status == "unavailable" ||
            allowClosed && observation.Status == "closed" || allowVerifiedRetiredDialog && observation.Status == "retired")
            return observation;
        if (observation.Status == "retired-popup" && allowVerifiedRetiredPopup)
            return observation;
        if (observation.Status == "ok" && observation.Window is not null && (request.Id is null || observation.Element is not null))
            return observation;
        string? detail = CleanNullable(observation.Detail);
        if (maximumErrorDetailLength is int limit && detail is { Length: > 0 } && detail.Length > limit)
            detail = detail[..limit];
        throw new InvalidOperationException($"Observation returned '{clean(observation.Status)}'. {detail}");
    }

    protected async Task<TestingObservation> ObserveTargetAsync(TestingRequest request, ActionAttempt attempt,
        CancellationToken token, bool allowUnsupported = false, bool recordText = true,
        bool allowAmbiguous = false, bool allowOverflow = false, bool allowStale = false,
        string? dialogToken = null, bool allowBlocked = false, bool allowClosed = false,
        int? maximumErrorDetailLength = null, bool allowVerifiedRetiredDialog = false,
        bool allowVerifiedRetiredPopup = false, bool allowComboBoxEditorKeyboard = false,
        bool allowUnavailable = false)
    {
        if (attempt.RequestedRegionKey is not null && attempt.ExactTarget is null)
            throw new InvalidOperationException("A region request requires an exact inspected control target.");
        if (attempt.ExactTarget is not { } exactTarget)
            return await ObserveAsync(request, attempt, token, allowUnsupported, recordText, allowAmbiguous,
                allowOverflow, allowStale, dialogToken, allowBlocked, allowClosed, maximumErrorDetailLength,
                allowVerifiedRetiredDialog, allowVerifiedRetiredPopup, allowUnavailable).ConfigureAwait(false);

        bool isComboBoxEditor = exactTarget.ComboBoxOwner is not null;
        TestingRequest exactRequest = request with
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exactTarget,
            ComboBoxEditorProtocol = isComboBoxEditor ? TestingProtocol.ComboBoxEditorProtocolName : null,
            ControlInspectionProtocol = attempt.RequestedRegionKey is null
                ? request.ControlInspectionProtocol : TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = attempt.RequestedRegionKey
        };
        TestingObservation observation = await ObserveAsync(exactRequest, attempt, token, allowUnsupported,
            recordText, allowAmbiguous, allowOverflow, allowStale, dialogToken,
            allowBlocked || isComboBoxEditor && allowComboBoxEditorKeyboard, allowClosed,
            maximumErrorDetailLength, allowVerifiedRetiredDialog, allowVerifiedRetiredPopup, allowUnavailable).ConfigureAwait(false);
        if (observation.ExactTargetProtocol != TestingProtocol.ExactTargetProtocolName)
            throw new NotSupportedException("The application host does not support exact inspected targets.");
        if ((observation.Status is "ok" or "blocked") && observation.ExactTarget != exactTarget)
            throw new InvalidDataException("The host did not echo the exact inspected target and marker.");
        if (attempt.RequestedRegionKey is { } requestedRegionKey)
        {
            if (observation.ControlInspectionProtocol != TestingProtocol.ControlInspectionProtocolName)
                throw new NotSupportedException("The application host does not support named control regions.");
            if (!string.Equals(observation.ControlInspectionRegionKey, requestedRegionKey, StringComparison.Ordinal))
                throw new InvalidDataException("The host did not echo the requested control region key.");
            ValidateRegionClickObservation(observation, requestedRegionKey);
        }
        if (isComboBoxEditor)
        {
            if (observation.ComboBoxEditorProtocol != TestingProtocol.ComboBoxEditorProtocolName)
                throw new NotSupportedException("The application host does not support exact ComboBox editor actions.");
            if (observation.Status == "ok" && observation.ComboBoxEditorKeyboardAdmitted is null)
                throw new InvalidDataException("The host omitted the current ComboBox editor keyboard admission.");
            if (allowComboBoxEditorKeyboard && observation.Window is { InputBlocked: true } &&
                observation.ComboBoxEditorKeyboardAdmitted != true)
                throw new InvalidOperationException("The ComboBox editor does not own the current keyboard input; no input was sent.");
            if (observation.Status == "blocked" &&
                (!allowComboBoxEditorKeyboard || observation.ComboBoxEditorKeyboardAdmitted != true))
                throw new InvalidOperationException("An active input owner or overlay blocked the ComboBox editor action.");
        }
        return observation;
    }

    private void ValidateRegionClickObservation(TestingObservation observation, string requestedKey)
    {
        if (observation.Status != "ok") return;
        if (observation.ControlInspection is not { Status: "ok", Regions: { Count: 1 } } details)
            throw new InvalidDataException("The host did not resolve exactly the requested control region.");
        TestingControlInspectionRegion region = details.Regions[0];
        if (region is null || region.Name != requestedKey)
            throw new InvalidDataException("The host did not resolve exactly the requested control region.");

        _ = ValidateBounds(region.LocalBounds, "local control region bounds") ??
            throw new InvalidDataException("The host omitted local control region bounds.");
        GubbTestBounds? visibleBounds = ValidateBounds(region.ClippedBounds, "visible control region bounds");
        if (visibleBounds is not { Width: > 0, Height: > 0 } clip)
            throw new InvalidOperationException($"Control region '{clean(requestedKey)}' has no visible area for input.");
        if (observation.Element is not { HitX: double x, HitY: double y } ||
            !double.IsFinite(x) || !double.IsFinite(y))
            throw new InvalidDataException("The host did not admit a point for the requested control region.");
        if (x <= clip.Left || x >= clip.Left + clip.Width ||
            y <= clip.Top || y >= clip.Top + clip.Height)
            throw new InvalidDataException("The admitted pointer point is outside the requested visible control region.");
    }

    private static void ValidateAnchoredPopupScope(TestingRequest request, TestingObservation observation)
    {
        long? requestedRoot = request.AnchoredPopupRootIdentity;
        long? observedRoot = observation.AnchoredPopupRootIdentity;
        if (requestedRoot == 0)
        {
            if (observedRoot is null && observation.Status is "not-ready" or "missing")
                return;
            if (observedRoot is not > 0)
                throw new InvalidDataException("Anchored popup discovery did not return a positive opening identity.");
            return;
        }
        if (requestedRoot is > 0)
        {
            if (observedRoot != requestedRoot)
                throw new InvalidDataException("The host did not echo the exact anchored popup opening identity.");
            return;
        }
        if (observedRoot is not null)
            throw new InvalidDataException("An ordinary observation returned an unexpected anchored popup scope.");
    }

    protected void SaveWindowInfo(TestingWindow window, nint keyboardWindow, uint keyboardProcessId)
    {
        string keyboardLayout = OperatingSystem.IsWindows()
            ? Win32TestDesktop.KeyboardLayout(keyboardWindow, keyboardProcessId)
            : "unavailable";
        WindowInfo = new GubbTestWindowInfo(clean(window.Id), window.Handle, clean(window.Host), clean(window.Renderer), clean(window.Frame),
            clean(window.Title), window.Scale, window.ContentX, window.ContentY, window.ContentWidth, window.ContentHeight,
            window.PixelWidth, window.PixelHeight, keyboardLayout);
    }

    protected static TestingRequest ElementRequest(string id, string? dialogPart, string? dialogLabel) =>
        ElementRequest(id, dialogPart, dialogLabel, null);

    protected static TestingRequest ElementRequest(string id, string? dialogPart, string? dialogLabel,
        string? dialogPartIdentity, string? dialogActionId = null)
    {
        if (dialogPart is null)
        {
            if (dialogLabel is not null || dialogPartIdentity is not null || dialogActionId is not null)
                throw new ArgumentException("Generated dialog labels and identities require a dialog part.");
            return new TestingRequest(id);
        }
        bool labelPart = dialogPart is "FileRow" or "ButtonLabel" or "PickerOverwriteAction" or "PromptAction";
        if (dialogPart is not ("FileName" or "FileRow" or "ButtonLabel" or "FilePickerLocation" or "PickerOverwriteAction" or "PromptAction") ||
            labelPart != (dialogLabel is not null) ||
            dialogLabel is { Length: 0 or > 512 } || dialogLabel?.IndexOf('\0') >= 0 ||
            dialogPart == "PickerOverwriteAction" && dialogLabel is not ("Cancel" or "Replace") ||
            dialogPart == "PromptAction" != (dialogActionId is not null) ||
            dialogActionId is { Length: 0 or > 512 } || dialogActionId?.IndexOf('\0') >= 0 ||
            dialogPartIdentity is { Length: 0 or > 256 })
            throw new ArgumentException("The generated dialog-part locator is invalid.");
        string? expectedId = dialogPart == "PromptAction"
            ? "gubb-dialog-prompt-action"
            : TestingProtocol.GeneratedDialogPartId(dialogPart);
        if (!string.Equals(id, expectedId, StringComparison.Ordinal))
            throw new ArgumentException("The generated dialog-part locator ID is invalid.", nameof(id));
        return new TestingRequest(id)
        {
            DialogPart = dialogPart,
            DialogLabel = dialogLabel,
            DialogPartIdentity = dialogPartIdentity,
            DialogActionId = dialogActionId
        };
    }

    protected static string? CheckPartIdentity(string? dialogPart, string? expectedIdentity, TestingElement element)
    {
        if (dialogPart is null) return null;
        if (element.DialogPartIdentity is not { Length: > 0 and <= 256 } identity)
            throw new InvalidDataException("The host did not return an identity for a generated dialog part.");
        if (expectedIdentity is not null && !string.Equals(identity, expectedIdentity, StringComparison.Ordinal))
            throw new InvalidOperationException("The generated dialog part changed identity during the action.");
        return identity;
    }

    protected static bool SamePromptActionWindow(TestingWindow before, TestingWindow after) =>
        before.Id == after.Id && before.Handle == after.Handle && before.Host == after.Host &&
        before.Revision == after.Revision && before.Scale == after.Scale &&
        before.PixelWidth == after.PixelWidth && before.PixelHeight == after.PixelHeight &&
        before.ContentX == after.ContentX && before.ContentY == after.ContentY &&
        before.ContentWidth == after.ContentWidth && before.ContentHeight == after.ContentHeight;

    protected static bool SameTargetBounds(TestingElement before, TestingElement after) =>
        before.Scope == after.Scope && before.Kind == after.Kind && before.Left == after.Left && before.Top == after.Top &&
        before.Width == after.Width && before.Height == after.Height &&
        before.DialogPartIdentity == after.DialogPartIdentity && before.PromptActionId == after.PromptActionId;

    protected void VerifyCanSendInput(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_stopped) throw new InvalidOperationException("The Gubb.UiPilot script has ended.");
        _inputStarted = true;
    }

    protected void RecordInsertion(ActionAttempt attempt, int attempted, int inserted) => Update(attempt, step => step with
    {
        AttemptedInputEvents = step.AttemptedInputEvents + attempted,
        InsertedInputEvents = step.InsertedInputEvents + inserted
    });

    protected void Update(ActionAttempt attempt, Func<GubbTestStep, GubbTestStep> update)
    {
        lock (InputGate) attempt.Step = update(attempt.Step);
    }

    protected string? CleanNullable(string? text) => text is null ? null : clean(text);

    protected sealed class ActionAttempt(GubbTestStep step, long? anchoredPopupRootIdentity = null,
        TestingExactTargetReference? exactTarget = null, string? requestedRegionKey = null,
        TestingOwnedWindowScope? ownedWindowScope = null, string? ownedWindowHandoffRootId = null,
        bool ownedWindowOwnerTarget = false)
    {
        internal GubbTestStep Step { get; set; } = step;
        internal string? LastObservationDetail { get; set; }
        internal long? AnchoredPopupRootIdentity { get; private set; } = anchoredPopupRootIdentity;
        internal TestingExactTargetReference? ExactTarget { get; } = exactTarget;
        internal string? RequestedRegionKey { get; } = requestedRegionKey;
        internal TestingOwnedWindowScope? OwnedWindowScope { get; } = ownedWindowScope;
        internal string? OwnedWindowHandoffRootId { get; } = ownedWindowHandoffRootId;
        internal TestingOwnedWindowScope? OwnedWindowHandoffScope { get; set; }
        internal bool OwnedWindowOwnerTarget { get; } = ownedWindowOwnerTarget;

        internal void PinAnchoredPopupRoot(long rootIdentity)
        {
            if (rootIdentity <= 0) throw new ArgumentOutOfRangeException(nameof(rootIdentity));
            if (AnchoredPopupRootIdentity is { } existing && existing != rootIdentity)
                throw new InvalidOperationException("The anchored popup opening changed during this action.");
            AnchoredPopupRootIdentity = rootIdentity;
        }
    }
}

internal sealed record GubbTestToolTipProofTarget(TestingToolTipTarget Pin, double LogicalX, double LogicalY,
    TestingWindow Window);
