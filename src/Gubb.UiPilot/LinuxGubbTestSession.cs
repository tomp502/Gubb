using Gubb.UiPilot.Protocol;
using System.Diagnostics;

namespace Gubb.UiPilot;

/// <summary>Runs the selected local Wayland actions over the authenticated child observation pipe.</summary>
internal sealed partial class LinuxGubbTestSession(Stream pipe, uint processId, string marker, TimeSpan actionTimeout,
    CancellationToken lifetime, Func<string, string> clean, LinuxUInputDevice input)
    : GubbTestSession(actionTimeout, lifetime, clean)
{
    private string? _windowId;
    private uint? _surfaceId;
    private TestingWaylandObservation? _wayland;
    private PointerMap? _map;
    private (int X, int Y)? _lastPointer;
    private bool _closeShortcutAttempted;
    private bool _pipeSynchronized = true;
    internal bool PipeSynchronized => _pipeSynchronized;

    internal override async Task WaitForReadyAsync(CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(), null, token).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false } window,
                Wayland: { KeyboardEntered: true } wayland })
            {
                ValidateWindow(window, wayland);
                SaveWindowInfo(window, 0, processId);
                _wayland = wayland;
                return;
            }
            if (observation.Status is not ("not-ready" or "ok"))
                throw new InvalidOperationException($"Linux Wayland readiness returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token) =>
        ObservePipeAsync(request, token);

    protected override void ObserveWindow(TestingRequest request, TestingObservation observation)
    {
        if (observation.Wayland is { } wayland)
        {
            if (observation.Window is { } window) ValidateWindow(window, wayland);
            else ValidateWayland(wayland);
            _wayland = wayland;
        }
    }

    private void ValidateWayland(TestingWaylandObservation wayland)
    {
        if (wayland.SurfaceId == 0 || wayland.Marker != marker || wayland.RequestedTitle != marker || wayland.TitleRevision != 0 ||
            (_surfaceId is uint surface && surface != wayland.SurfaceId))
            throw new InvalidOperationException("The authenticated Linux observation does not belong to the launched Wayland surface.");
        _surfaceId = wayland.SurfaceId;
    }

    private void ValidateWindow(TestingWindow window, TestingWaylandObservation wayland)
    {
        ValidateWayland(wayland);
        if (window.Host != "Wayland" || window.Handle != 0 || window.Id.Length == 0 ||
            (_windowId is { } id && id != window.Id))
            throw new InvalidOperationException("The authenticated Linux observation does not belong to the launched Wayland window.");
        _windowId = window.Id;
    }

    protected override async Task ClickAsync(string id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null)
    {
        if (dataGridCell is not null)
        {
            await ClickDataGridCellAsync(id, dataGridCell, attempt, token).ConfigureAwait(false);
            return;
        }
        if (requireMenuHeader)
        {
            if (dialogToken is not null || expectedMenuRegistrationId is not { } registration ||
                expectedMenuAttachment is not { } attachment)
                throw new InvalidOperationException("The Wayland menu header has no current registered owner identity.");

            await ClickTypedPointAsync(attempt, token,
                (x, y, after) => ObserveAsync(new TestingRequest(id, x, y)
                { AfterInputSequence = after, MenuProtocol = TestingProtocol.MenuV2 }, attempt, token, recordText: false),
                observation => observation.Element is { HitX: { } x, HitY: { } y } ? (x, y) : null,
                observation => observation is { Status: "ok", MenuProtocol: TestingProtocol.MenuV2,
                    Menu: null, Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false },
                    Element: { MenuBarHeader: true, Enabled: true, Visible: true,
                        MenuBarRegistrationId: var currentRegistration, MenuBarAttachment: var currentAttachment } } &&
                    currentRegistration == registration && currentAttachment == attachment,
                (first, second) => SameMenuHeader(first.Element, second.Element, registration, attachment))
                .ConfigureAwait(false);
            return;
        }
        if (dialogPart is not null)
            throw new NotSupportedException("Local Linux pointer input currently supports ordinary stable-ID elements only.");
        TestingObservation selected = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { } window, Wayland: { } wayland,
                Element: { Enabled: true, Visible: true, HitX: double hitX, HitY: double hitY } element } || element.Id != id)
            throw new InvalidOperationException("The selected Wayland element has no current eligible hit point.");
        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        selected = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { } currentWindow, Wayland: { } currentWayland,
                Element: { Enabled: true, Visible: true, HitX: double currentHitX, HitY: double currentHitY } currentElement } ||
            currentElement.Id != id || currentWindow.Id != window.Id)
            throw new InvalidOperationException("The selected Wayland element or owning window changed during local pointer calibration.");
        window = currentWindow;
        wayland = currentWayland;
        hitX = currentHitX;
        hitY = currentHitY;
        (int x, int y) = map.ToInput(hitX, hitY);
        (TestingObservation before, double actualX, double actualY, TestingWaylandInputReceipt motion) =
            await ConfirmPointerTargetAsync(id, currentElement, hitX, hitY, window, wayland, attempt, token, x, y)
            .ConfigureAwait(false);
        TestingWaylandObservation baseline = before.Wayland!;
        var evidence = new GubbTestWaylandInput("unconfirmed", baseline.InputSequence, 0x110,
            ToEvent(motion), []);
        Update(attempt, step => step with { Phase = "local Linux uinput click", LogicalHitX = hitX, LogicalHitY = hitY });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(baseline);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = (x, y);
            Update(attempt, step => step with { WaylandInput = evidence });
        }
        await ConfirmInputAsync(id, currentElement, baseline, actualX, actualY, evidence, "pointer-button", attempt, token).ConfigureAwait(false);
    }

    private async Task<(TestingObservation Observation, double ActualX, double ActualY, TestingWaylandInputReceipt Motion)> ConfirmPointerTargetAsync(
        string id, TestingElement selectedElement, double x, double y, TestingWindow window, TestingWaylandObservation wayland,
        ActionAttempt attempt, CancellationToken token, int inputX, int inputY)
    {
        Update(attempt, step => step with { Phase = "confirm local Wayland pointer mapping" });
        if (_lastPointer == (inputX, inputY))
        {
            int awayX = inputX <= 65279 ? inputX + 256 : inputX - 256;
            var away = await MoveAndObserveAsync(awayX, inputY, wayland, wayland.InputSequence, requireEntry: false, token).ConfigureAwait(false);
            wayland = away.Observation.Wayland ?? wayland;
        }
        var (moved, motion) = await MoveAndObserveAsync(inputX, inputY, wayland,
            wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        _lastPointer = (inputX, inputY);
        if (moved is not { Status: "ok", Window: { } current, Wayland: { PointerEntered: true } observed } ||
            current.Id != window.Id || !current.KeyboardFocused || current.PointerX is not double actualX || current.PointerY is not double actualY ||
            Math.Abs(actualX - x) > 1 || Math.Abs(actualY - y) > 1 || motion.ContentX is not double contentX ||
            motion.ContentY is not double contentY || Math.Abs(contentX - observed.Geometry.ViewportX - actualX) > 1 ||
            Math.Abs(contentY - observed.Geometry.ViewportY - actualY) > 1)
            throw new InvalidOperationException("The local Wayland pointer did not reach the selected point on the authenticated surface.");

        TestingObservation exact = await ObserveAsync(new TestingRequest(id, actualX, actualY)
            { AfterInputSequence = observed.InputSequence }, attempt, token).ConfigureAwait(false);
        if (ReadBatch(exact, observed.InputSequence).Length != 0)
            throw new InvalidOperationException("The Wayland pointer moved during the exact local hit recheck.");
        if (exact is not { Status: "ok", Window: { } exactWindow, Wayland: { PointerEntered: true } exactWayland,
                Element: { Enabled: true, Visible: true, HitX: double exactX, HitY: double exactY } target } ||
            exactWindow.Id != window.Id || !exactWindow.KeyboardFocused || target.Id != id || exactX != actualX || exactY != actualY ||
            exactWindow.InputBlocked || exactWindow.PointerX != actualX || exactWindow.PointerY != actualY ||
            exactWayland.Geometry != observed.Geometry || target.Kind != selectedElement.Kind || target.Scope != selectedElement.Scope ||
            target.Left != selectedElement.Left || target.Top != selectedElement.Top ||
            target.Width != selectedElement.Width || target.Height != selectedElement.Height)
            throw new InvalidOperationException("The delivered local Wayland point no longer hits the selected stable element.");
        VerifySameSurface(wayland);
        return (exact, actualX, actualY, motion);
    }

    private async Task<(TestingObservation Observation, TestingWaylandInputReceipt Motion)> MoveAndObserveAsync(int x, int y,
        TestingWaylandObservation expected, long after, bool requireEntry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(expected);
            input.Move(x, y);
        }
        _lastPointer = (x, y);
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = after }, null, token).ConfigureAwait(false);
            if (observation.Wayland is { } currentWayland)
            {
                VerifySameSurface(expected);
                if (TryGetUsableCurrentMotion(observation, expected, after, _windowId!, requireEntry,
                    out TestingWaylandInputReceipt motion))
                    return (observation, motion);
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Local pointer mapping observation returned '{observation.Status}'. {observation.Detail}");
            if (observation.Wayland?.Input is { } inputBatch && inputBatch.Status != "ok")
                throw new InvalidOperationException($"Local pointer mapping input receipts returned '{inputBatch.Status}'.");
            if (observation.Status == "ok" && observation.Wayland?.Input is not { Status: "ok" })
                throw new InvalidOperationException("Wayland input receipts were unavailable during local pointer mapping.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private bool TryGetUsableCurrentMotion(TestingObservation observation, TestingWaylandObservation expected,
        long after, string windowId, bool requireEntry, out TestingWaylandInputReceipt motion)
    {
        motion = default;
        if (observation.Wayland is not { Input: { Status: "ok" } } wayland) return false;
        TestingWaylandInputReceipt[] batch = ReadBatch(observation, after);
        if (batch.Any(receipt => receipt.Kind is not ("pointer-enter" or "pointer-motion" or "pointer-leave")))
            throw new InvalidOperationException("Non-pointer input changed during local pointer movement.");

        TestingWaylandInputReceipt? latestPointer = null;
        foreach (TestingWaylandInputReceipt receipt in batch)
            latestPointer = receipt;
        if (latestPointer is not { } latest || observation.Status != "ok" ||
            observation.Window is not { } window || window.Id != windowId)
            return false;

        VerifySameSurface(expected);
        motion = latest;
        if (latest.Kind == "pointer-leave")
            return !requireEntry && !wayland.PointerEntered;

        bool inside = latest.InsideNativeContent == true && latest.InsideViewport == true;
        if (!inside) return !requireEntry;
        if (!wayland.PointerEntered || window.PointerX is not { } pointerX || window.PointerY is not { } pointerY ||
            latest.ContentX is not { } contentX || latest.ContentY is not { } contentY ||
            contentX - wayland.Geometry.ViewportX != pointerX || contentY - wayland.Geometry.ViewportY != pointerY)
            return false;

        return true;
    }

    private async Task<PointerMap> CalibrateAsync(ActionAttempt attempt, CancellationToken token)
    {
        if (_map is { } current) return current;
        TestingObservation initial = await ObserveAsync(new TestingRequest(), attempt, token).ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { KeyboardFocused: true } window, Wayland: { } wayland })
            throw new InvalidOperationException("The authenticated Wayland window is not focused; no local pointer input was sent.");
        var acquisitionPoints = new[]
        {
            (32768, 32768), (34816, 32768), (30720, 32768), (32768, 30720), (32768, 34816)
        };
        (TestingObservation Observation, TestingWaylandInputReceipt Motion, int X, int Y)? first = null;
        long cursor = wayland.InputSequence;
        foreach ((int x, int y) in acquisitionPoints)
        {
            token.ThrowIfCancellationRequested();
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(wayland);
                input.Move(x, y);
            }
            _lastPointer = (x, y);
            var sample = await WaitForAcquisitionMotionAsync(wayland, cursor, window.Id, token).ConfigureAwait(false);
            if (_wayland is { Input: { Status: "ok" } } validatedWayland)
                cursor = validatedWayland.InputSequence;
            if (sample is { } acquired)
            {
                first = (acquired.Observation, acquired.Motion, x, y);
                wayland = acquired.Observation.Wayland!;
                break;
            }
        }
        if (first is not { } origin || origin.Observation.Window is not { } originWindow ||
            originWindow.PointerX is not { } originX || originWindow.PointerY is not { } originY || origin.Motion.ContentX is not { } contentX ||
            origin.Motion.ContentY is not { } contentY || origin.Observation.Wayland is not { } originWayland ||
            contentX - originWayland.Geometry.ViewportX != originX || contentY - originWayland.Geometry.ViewportY != originY)
            throw new InvalidOperationException("Bounded movement-only probes near the desktop centre did not enter the authenticated Wayland surface.");

        int xDelta = originX < originWindow.ContentWidth / 2 ? 256 : -256;
        int yDelta = originY < originWindow.ContentHeight / 2 ? 256 : -256;
        int xProbe = origin.X + xDelta;
        int yProbe = origin.Y + yDelta;
        if ((uint)xProbe > 65535 || (uint)yProbe > 65535)
            throw new InvalidOperationException("The Wayland surface has no room for separated local pointer mapping probes.");
        (TestingObservation xObservation, TestingWaylandInputReceipt xMotion) = await MoveAndObserveAsync(xProbe, origin.Y,
            originWayland, originWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        (TestingObservation yObservation, TestingWaylandInputReceipt yMotion) = await MoveAndObserveAsync(origin.X, yProbe,
            xObservation.Wayland!, xObservation.Wayland!.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (xObservation.Window?.PointerX is not { } xSurface || yObservation.Window?.PointerY is not { } ySurface ||
            xMotion.ContentX is not { } xContent || yMotion.ContentY is not { } yContent ||
            xContent - xObservation.Wayland!.Geometry.ViewportX != xSurface ||
            yContent - yObservation.Wayland!.Geometry.ViewportY != ySurface)
            throw new InvalidOperationException("The separated local pointer probes did not return current surface-local positions.");
        double xScale = (xSurface - originX) / (xProbe - origin.X);
        double yScale = (ySurface - originY) / (yProbe - origin.Y);
        if (!double.IsFinite(xScale) || !double.IsFinite(yScale) || Math.Abs(xScale) < 0.000001 || Math.Abs(yScale) < 0.000001 ||
            Math.Abs(xObservation.Window!.PointerY!.Value - originY) > 1 ||
            Math.Abs(yObservation.Window!.PointerX!.Value - originX) > 1)
            throw new InvalidOperationException("The movement-only local Wayland mapping probes were not separable on both axes.");
        _map = new PointerMap(xScale, yScale, originX - origin.X * xScale, originY - origin.Y * yScale);
        _lastPointer = (origin.X, yProbe);
        return _map;
    }

    private async Task<(TestingObservation Observation, TestingWaylandInputReceipt Motion)?> WaitForAcquisitionMotionAsync(
        TestingWaylandObservation expected, long after, string windowId, CancellationToken token)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromMilliseconds(250))
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = after }, null, token)
                .ConfigureAwait(false);
            if (observation.Wayland is { } wayland)
            {
                VerifySameSurface(expected);
                if (wayland.Input is { Status: "ok" })
                {
                    if (TryGetUsableCurrentMotion(observation, expected, after, windowId, requireEntry: true,
                        out TestingWaylandInputReceipt motion))
                    {
                        return (observation, motion);
                    }
                }
                else if (wayland.Input is { } inputBatch)
                    throw new InvalidOperationException($"Local pointer acquisition input receipts returned '{inputBatch.Status}'.");
                else if (observation.Status == "ok")
                    throw new InvalidOperationException("Wayland input receipts were unavailable during local pointer calibration.");
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Local pointer acquisition returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        return null;
    }

    protected override async Task PressAsync(GubbTestKey key, ushort code, string? dialogToken, ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null) throw new NotSupportedException("Local Linux key input does not support scoped dialogs.");
        uint evdev = key switch
        {
            GubbTestKey.Digit7 => 8, GubbTestKey.Enter => 28, GubbTestKey.Escape => 1,
            _ => throw new NotSupportedException($"Local Linux key '{key}' is not supported; no key was sent.")
        };
        TestingObservation before;
        while (true)
        {
            before = await ObserveAsync(new TestingRequest(), attempt, token).ConfigureAwait(false);
            if (before is { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false }, Wayland: { KeyboardEntered: true } }) break;
            if (before.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Keyboard focus observation returned '{before.Status}'. {before.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        TestingWaylandObservation wayland = before.Wayland!;
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, evdev, null, []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            input.Press(evdev, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { Phase = "local Linux uinput key", WaylandInput = evidence });
        }
        await ConfirmInputAsync(null, null, wayland, null, null, evidence, "keyboard-key", attempt, token).ConfigureAwait(false);
    }

    protected override async Task RequestMainWindowCloseCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveAsync(new TestingRequest(), attempt, token).ConfigureAwait(false);
        if (before is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false }, Wayland: { KeyboardEntered: true } wayland })
            throw new InvalidOperationException("The authenticated Wayland window is not freshly keyboard-focused; normal close was not requested.");
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            _closeShortcutAttempted = true;
            input.PressCloseShortcut((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        Update(attempt, step => step with { Phase = "GNOME compositor Alt+F4 close request", Status = "compositor-close-requested" });
    }

    internal async Task RequestCleanupCloseAsync(CancellationToken token)
    {
        if (_closeShortcutAttempted)
            throw new InvalidOperationException("The compositor close shortcut was already attempted; it will not be replayed.");
        if (!_pipeSynchronized) throw new InvalidOperationException("The observation pipe is not synchronised after a failed exchange; close input was skipped.");
        TestingObservation before = await ObserveAsync(new TestingRequest(), null, token).ConfigureAwait(false);
        if (before is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false }, Wayland: { KeyboardEntered: true } wayland })
            throw new InvalidOperationException("Fresh authenticated keyboard focus was unavailable; the compositor close shortcut was not sent.");
        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            VerifySameSurface(wayland);
            _closeShortcutAttempted = true;
            input.PressCloseShortcut();
        }
    }

    private async Task ConfirmInputAsync(string? id, TestingElement? expectedElement, TestingWaylandObservation before, double? x, double? y,
        GubbTestWaylandInput evidence, string kind, ActionAttempt attempt, CancellationToken token)
    {
        if (x is not null && evidence.TargetMotion is null)
            throw new InvalidOperationException("The click has no authenticated pointer-motion receipt to bind its button pair.");
        long cursor = before.InputSequence;
        var events = new List<GubbTestWaylandEvent>(2);
        while (true)
        {
            TestingObservation observed = await ObserveAsync(new TestingRequest
                { AfterInputSequence = cursor }, attempt, token).ConfigureAwait(false);
            TestingWaylandInputReceipt[] batch;
            if (observed.Wayland?.Input is { Status: "ok" }) batch = ReadBatch(observed, cursor);
            else if (observed.Wayland?.Input is { } inputBatch)
                throw new InvalidOperationException($"Wayland input receipts returned '{inputBatch.Status}' during delivery confirmation.");
            else if (observed.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            else throw new InvalidOperationException("Wayland input receipts were unavailable during delivery confirmation.");
            VerifySameSurface(before);
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                if (receipt.Kind == "pointer-leave")
                    throw new InvalidOperationException("The authenticated Wayland pointer left the surface during input delivery confirmation.");
                if (receipt.Kind is "keyboard-leave" or "keyboard-enter")
                    throw new InvalidOperationException("The authenticated Wayland keyboard focus changed during delivery confirmation.");
                if (receipt.Kind != kind || receipt.Code != evidence.Code || receipt.Serial is null || receipt.Time is null ||
                    events.Count == 2 || receipt.Down != (events.Count == 0) ||
                    x is not null && (receipt.ContentX != evidence.TargetMotion?.ContentX ||
                        receipt.ContentY != evidence.TargetMotion?.ContentY || receipt.FixedX != evidence.TargetMotion?.FixedX ||
                        receipt.FixedY != evidence.TargetMotion?.FixedY))
                    throw new InvalidOperationException("The Wayland receipt did not contain one unambiguous matching input down/up pair.");
                events.Add(new GubbTestWaylandEvent(receipt.Sequence, receipt.Kind, receipt.SurfaceId, receipt.Serial, receipt.Time,
                    receipt.Code, receipt.Down, receipt.FixedX, receipt.FixedY, receipt.ContentX, receipt.ContentY, receipt.Geometry.ConfigureGeneration));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = events.ToArray() } });
            }
            if (observed.Status == "not-ready")
            {
                if (kind == "pointer-button" && observed.Wayland?.PointerEntered == false)
                    throw new InvalidOperationException("The authenticated Wayland pointer left the surface during button delivery confirmation.");
                if (observed.Wayland?.KeyboardEntered == false)
                    throw new InvalidOperationException("The authenticated Wayland keyboard focus was lost during input delivery confirmation.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observed.Status != "ok" || observed.Window is not { } window || window.Id != _windowId)
                throw new InvalidOperationException("The authenticated Wayland window was unavailable during input delivery confirmation.");
            if (kind == "pointer-button" && observed.Wayland?.PointerEntered != true)
                throw new InvalidOperationException("The authenticated Wayland pointer left the surface during button delivery confirmation.");
            if (window.KeyboardFocused != true || observed.Wayland?.KeyboardEntered != true)
                throw new InvalidOperationException("The authenticated Wayland keyboard focus was lost during input delivery confirmation.");
            bool blocked = window.InputBlocked;
            if (blocked && !(kind == "pointer-button" && events.Count is 1 or 2))
                throw new InvalidOperationException("An input blocker appeared outside the confirmed pointer-button down/up sequence.");
            if (events.Count == 2 && !blocked)
            {
                while (true)
                {
                    TestingRequest request = id is null ? new TestingRequest { AfterInputSequence = cursor } :
                        new TestingRequest(id, x, y) { AfterInputSequence = cursor };
                    TestingObservation final = await ObserveAsync(request, attempt, token).ConfigureAwait(false);
                    TestingWaylandInputReceipt[] finalBatch;
                    if (final.Wayland?.Input is { Status: "ok" }) finalBatch = ReadBatch(final, cursor);
                    else if (final.Wayland?.Input is { } finalInput)
                        throw new InvalidOperationException($"Wayland input receipts returned '{finalInput.Status}' during the final input check.");
                    else if (final.Status == "not-ready")
                    {
                        await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                        continue;
                    }
                    else throw new InvalidOperationException("Wayland input receipts were unavailable during the final input check.");
                    if (finalBatch.Any(receipt => receipt.Kind == "pointer-leave"))
                        throw new InvalidOperationException("The authenticated Wayland pointer left the surface during the final input check.");
                    if (finalBatch.Any(receipt => receipt.Kind is "keyboard-leave" or "keyboard-enter"))
                        throw new InvalidOperationException("The authenticated Wayland keyboard focus changed during the final input check.");
                    VerifySameSurface(before);
                    if (final.Status == "not-ready")
                    {
                        await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                        continue;
                    }
                    if (finalBatch.Length != 0)
                        throw new InvalidOperationException("Wayland input changed during the final local target recheck.");
                    if (final is not { Status: "ok", Window: { } finalWindow, Wayland: { } finalWayland } ||
                        finalWindow.Id != _windowId || finalWindow.InputBlocked || finalWayland.Geometry != before.Geometry ||
                        kind == "keyboard-key" && (finalWindow.KeyboardFocused != true || finalWayland.KeyboardEntered != true) ||
                        kind == "pointer-button" && (finalWayland.PointerEntered != true || finalWindow.KeyboardFocused != true ||
                            finalWindow.PointerX != x || finalWindow.PointerY != y ||
                            final.Element is not { } finalElement || finalElement.Id != id || finalElement.Enabled != true || finalElement.Visible != true ||
                            finalElement.HitX != x || finalElement.HitY != y || expectedElement is null ||
                            finalElement.Kind != expectedElement.Kind || finalElement.Scope != expectedElement.Scope ||
                            finalElement.Left != expectedElement.Left || finalElement.Top != expectedElement.Top ||
                            finalElement.Width != expectedElement.Width || finalElement.Height != expectedElement.Height))
                        throw new InvalidOperationException("The delivered Wayland input target or focus changed after input.");
                    Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = events.ToArray() } });
                    return;
                }
            }
            if (observed.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Wayland input receipt returned '{observed.Status}'. {observed.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ObservePipeAsync(TestingRequest request, CancellationToken token)
    {
        try
        {
            await TestingProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
            return await TestingProtocol.ReadAsync<TestingObservation>(pipe, token).ConfigureAwait(false);
        }
        catch
        {
            _pipeSynchronized = false;
            throw;
        }
    }

    private void VerifySameSurface(TestingWaylandObservation expected)
    {
        if (_wayland is not { } current || current.SurfaceId != expected.SurfaceId || current.Marker != expected.Marker ||
            current.TitleRevision != expected.TitleRevision || current.Geometry != expected.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or geometry changed before local input.");
    }

    private TestingWaylandInputReceipt[] ReadBatch(TestingObservation observation, long after)
    {
        if (observation.Wayland is not { Input: { Status: "ok" } batch } wayland ||
            after < 0 || wayland.InputSequence < after || wayland.InputSequence - after != batch.Receipts.Length)
            throw new InvalidOperationException("The Wayland input receipt cursor is unavailable or incomplete.");
        long sequence = after;
        foreach (TestingWaylandInputReceipt receipt in batch.Receipts)
            if (receipt.Sequence != ++sequence || receipt.SurfaceId != _surfaceId || receipt.TitleRevision != wayland.TitleRevision || receipt.Geometry != wayland.Geometry)
                throw new InvalidOperationException("The Wayland input receipt sequence belongs to a changed surface or geometry.");
        return batch.Receipts;
    }

    private static GubbTestWaylandEvent ToEvent(TestingWaylandInputReceipt receipt) =>
        new(receipt.Sequence, receipt.Kind, receipt.SurfaceId, receipt.Serial, receipt.Time, receipt.Code, receipt.Down,
            receipt.FixedX, receipt.FixedY, receipt.ContentX, receipt.ContentY, receipt.Geometry.ConfigureGeneration)
        { Value = receipt.Value };

    private sealed record PointerMap(double ScaleX, double ScaleY, double OffsetX, double OffsetY)
    {
        internal (int X, int Y) ToInput(double surfaceX, double surfaceY)
        {
            int x = checked((int)Math.Round((surfaceX - OffsetX) / ScaleX));
            int y = checked((int)Math.Round((surfaceY - OffsetY) / ScaleY));
            if ((uint)x > 65535 || (uint)y > 65535) throw new InvalidOperationException("The selected hit point is outside the calibrated uinput range.");
            return (x, y);
        }
    }

    protected override Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell, string text, ActionAttempt attempt,
        CancellationToken token) => Unsupported();
    protected override Task PressChordAsync(GubbTestChord chord, string? dialogToken, ActionAttempt attempt, CancellationToken token) => Unsupported();
    protected override Task TypeTextAsync(string id, string text, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token) => Unsupported();
    protected override Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel, int detents,
        ActionAttempt attempt, CancellationToken token) => Unsupported();
    protected override Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken, ActionAttempt attempt,
        CancellationToken token) => Unsupported();
    protected override Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor, int detents,
        ActionAttempt attempt, CancellationToken token) => Unsupported();
    protected override Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId, string? exactLabel,
        GubbTestMenuRow? row, ActionAttempt attempt, CancellationToken token) =>
        Task.FromResult(GubbTestMenuActionOutcome.Unsupported);

    private static Task Unsupported() => Task.FromException(new NotSupportedException("This Linux UiPilot operation is not yet supported."));

}
