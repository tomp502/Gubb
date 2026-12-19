using Gubb.UiPilot.Protocol;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    protected override async Task DoubleClickTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token)
    {
        TextEditorPointerAdmission admission = await AdmitWaylandTextEditorPointAsync(id, x, y, editorRelative,
            attempt, token).ConfigureAwait(false);
        PointerMap map = admission.Map ?? throw new InvalidOperationException("The TextEditor pointer map was not retained after calibration.");
        (int inputX, int inputY) = map.ToInput(admission.X, admission.Y, admission.Wayland.Geometry);
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(inputX, inputY,
            admission.Wayland, admission.Wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { Id: var windowId, PointerX: { } pointerX, PointerY: { } pointerY },
                Wayland: { } movedWayland } || windowId != admission.Window.Id ||
            Math.Abs(pointerX - admission.X) > 1 || Math.Abs(pointerY - admission.Y) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted TextEditor point.");

        TestingObservation exactInput = await ObserveAsync(new TestingRequest { AfterInputSequence = movedWayland.InputSequence },
            attempt, token).ConfigureAwait(false);
        if (ReadBatch(exactInput, movedWayland.InputSequence).Length != 0 ||
            exactInput is not { Status: "ok", Window: { } exactWindow, Wayland: { } exactWayland } ||
            exactWindow.Id != admission.Window.Id || !exactWindow.KeyboardFocused || exactWindow.InputBlocked ||
            exactWindow.PointerX != pointerX || exactWindow.PointerY != pointerY || exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or pointer changed before the TextEditor double click.");
        TestingObservation exactTarget = await ObserveWaylandTextEditorPointAsync(id, admission.X, admission.Y,
            attempt, token).ConfigureAwait(false);
        RequireWaylandTextEditorPoint(exactTarget, admission, movedWayland.InputSequence);

        var evidence = new GubbTestWaylandInput("unconfirmed", movedWayland.InputSequence, 0x110, ToEvent(motion), []);
        long firstClickTicks = Stopwatch.GetTimestamp();
        Update(attempt, step => step with { Phase = "local Linux TextEditor first click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(movedWayland);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        await ConfirmInputAsync(movedWayland, pointerX, pointerY, evidence, "pointer-button", attempt, token,
            [(0x110, true), (0x110, false)]).ConfigureAwait(false);

        TestingWaylandObservation afterFirstClick = _wayland ?? movedWayland;
        TestingObservation secondInput = await ObserveAsync(new TestingRequest
            { AfterInputSequence = afterFirstClick.InputSequence }, attempt, token).ConfigureAwait(false);
        if (ReadBatch(secondInput, afterFirstClick.InputSequence).Length != 0 ||
            secondInput is not { Status: "ok", Window: { } secondWindow, Wayland: { } secondWayland } ||
            secondWindow.Id != admission.Window.Id || !secondWindow.KeyboardFocused || secondWindow.InputBlocked ||
            secondWindow.PointerX != pointerX || secondWindow.PointerY != pointerY || secondWayland.Geometry != afterFirstClick.Geometry)
            throw new InvalidOperationException("The TextEditor or pointer changed after the first click; no second click was sent.");
        TestingObservation secondTarget = await ObserveWaylandTextEditorPointAsync(id, admission.X, admission.Y,
            attempt, token).ConfigureAwait(false);
        RequireWaylandTextEditorPointAfterClick(secondTarget, admission, afterFirstClick.InputSequence);
        if (Stopwatch.GetElapsedTime(firstClickTicks) >= DataGridDoubleClickInterval)
            throw new TimeoutException("The TextEditor double-click interval expired before the second click; no second click was sent.");

        evidence = evidence with { AfterSequence = afterFirstClick.InputSequence, Events = [] };
        Update(attempt, step => step with { Phase = "local Linux TextEditor second click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(afterFirstClick);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        await ConfirmInputAsync(afterFirstClick, pointerX, pointerY, evidence, "pointer-button", attempt, token,
            [(0x110, true), (0x110, false)]).ConfigureAwait(false);
        if (Stopwatch.GetElapsedTime(firstClickTicks) >= DataGridDoubleClickInterval)
            throw new TimeoutException("The second TextEditor click exceeded the native double-click interval.");
    }

    protected override async Task DragTextEditorSelectionCoreAsync(string id, double startX, double startY,
        double endX, double endY, bool editorRelative, ActionAttempt attempt, CancellationToken token)
    {
        TextEditorPointerAdmission admission = await AdmitWaylandTextEditorPointAsync(id, startX, startY, editorRelative,
            attempt, token).ConfigureAwait(false);
        if (!double.IsFinite(endX) || !double.IsFinite(endY))
            throw new ArgumentOutOfRangeException(nameof(endX));
        double logicalEndX = editorRelative ? endX + admission.Scroll.ViewportLeft : endX;
        double logicalEndY = editorRelative ? endY + admission.Scroll.ViewportTop : endY;
        if (!IsInsideTextEditorViewport(admission.Scroll, logicalEndX, logicalEndY))
            throw new InvalidOperationException("The requested selection endpoint is outside the current TextEditor viewport.");

        PointerMap map = admission.Map ?? throw new InvalidOperationException("The TextEditor pointer map was not retained after calibration.");
        (int startInputX, int startInputY) = map.ToInput(admission.X, admission.Y, admission.Wayland.Geometry);
        (TestingObservation moved, TestingWaylandInputReceipt startMotion) = await MoveAndObserveAsync(startInputX, startInputY,
            admission.Wayland, admission.Wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { Id: var windowId, PointerX: { } startPointerX, PointerY: { } startPointerY },
                Wayland: { } movedWayland } || windowId != admission.Window.Id ||
            Math.Abs(startPointerX - admission.X) > 1 || Math.Abs(startPointerY - admission.Y) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted TextEditor selection start.");
        TestingObservation exactInput = await ObserveAsync(new TestingRequest
            { AfterInputSequence = movedWayland.InputSequence }, attempt, token).ConfigureAwait(false);
        if (ReadBatch(exactInput, movedWayland.InputSequence).Length != 0)
            throw new InvalidOperationException("Wayland input changed before the TextEditor selection drag.");
        TestingObservation exactStart = await ObserveWaylandTextEditorPointAsync(id, startPointerX, startPointerY,
            attempt, token).ConfigureAwait(false);
        if (exactStart.Window is not { } exactStartWindow || exactStartWindow.PointerX != startPointerX ||
            exactStartWindow.PointerY != startPointerY)
            throw new InvalidOperationException("The observed TextEditor selection start is no longer the current pointer point.");
        RequireWaylandTextEditorPoint(exactStart, admission with { X = startPointerX, Y = startPointerY },
            movedWayland.InputSequence);

        var confirmedEvents = new List<GubbTestWaylandEvent>();
        var evidence = new GubbTestWaylandInput("unconfirmed", movedWayland.InputSequence, 0x110, ToEvent(startMotion), []);
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "local Linux TextEditor selection down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(movedWayland);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(movedWayland, startPointerX, startPointerY, evidence, "pointer-button", attempt, token,
                [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);

            TestingObservation captured = await ObserveWaylandTextEditorPointAsync(id, null, null,
                attempt, token).ConfigureAwait(false);
            if (captured is not { Status: "ok", Window: { Id: var capturedWindowId, InputBlocked: true, KeyboardFocused: true },
                    Wayland: { SurfaceId: var capturedSurfaceId, KeyboardEntered: true },
                    TextEditorScroll: { SelectionGestureGeneration: > 0 } capturedScroll } ||
                capturedWindowId != admission.Window.Id || capturedSurfaceId != movedWayland.SurfaceId ||
                capturedScroll.ElementIdentity != admission.Identity || capturedScroll.ElementAttachment != admission.Attachment ||
                capturedScroll.ContentRevision != admission.Scroll.ContentRevision)
                throw new InvalidOperationException("The exact TextEditor did not retain the Wayland selection press.");
            long gestureGeneration = capturedScroll.SelectionGestureGeneration!.Value;
            var continuation = new TestingTextEditorSelectionContinuation(admission.Identity, gestureGeneration,
                admission.Attachment, capturedScroll.ContentRevision, capturedScroll.LayoutRevision);
            TestingObservation capturedStart = await ObserveWaylandTextEditorPointAsync(id, startPointerX, startPointerY,
                attempt, token, continuation).ConfigureAwait(false);
            RequireWaylandTextEditorSelectionPoint(capturedStart, admission, continuation, startPointerX, startPointerY);

            (int endInputX, int endInputY) = map.ToInput(logicalEndX, logicalEndY, movedWayland.Geometry);
            TestingWaylandObservation currentWayland = _wayland ?? movedWayland;
            (TestingObservation movedEnd, _) = await MoveAndObserveAsync(endInputX, endInputY,
                currentWayland, currentWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
            if (movedEnd is not { Status: "ok", Window: { PointerX: { } endPointerX, PointerY: { } endPointerY },
                    Wayland: { } endWayland } ||
                Math.Abs(endPointerX - logicalEndX) > 1 || Math.Abs(endPointerY - logicalEndY) > 1)
                throw new InvalidOperationException("The Wayland pointer did not reach the admitted TextEditor selection endpoint.");
            TestingObservation exactEndInput = await ObserveAsync(new TestingRequest
                { AfterInputSequence = endWayland.InputSequence }, attempt, token).ConfigureAwait(false);
            if (ReadBatch(exactEndInput, endWayland.InputSequence).Length != 0 ||
                exactEndInput is not { Status: "ok", Window: { Id: var endWindowId, InputBlocked: true, KeyboardFocused: true,
                        PointerX: { } exactEndX, PointerY: { } exactEndY }, Wayland: { } exactEndWayland } ||
                endWindowId != admission.Window.Id || Math.Abs(exactEndX - logicalEndX) > 1 ||
                Math.Abs(exactEndY - logicalEndY) > 1 || exactEndWayland.Geometry != endWayland.Geometry)
                throw new InvalidOperationException("The authenticated Wayland capture or pointer changed before selection release.");
            TestingObservation endpoint = await ObserveWaylandTextEditorPointAsync(id, exactEndX, exactEndY,
                attempt, token, continuation).ConfigureAwait(false);
            RequireWaylandTextEditorSelectionPoint(endpoint, admission, continuation, exactEndX, exactEndY);
            if (endpoint.Wayland?.InputSequence != endWayland.InputSequence)
                throw new InvalidOperationException("Wayland input changed during the exact TextEditor selection recheck.");

            evidence = evidence with { AfterSequence = endWayland.InputSequence };
            Update(attempt, step => step with { Phase = "local Linux TextEditor selection up" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(endWayland);
                input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
            await ConfirmInputAsync(endWayland, null, null, evidence, "pointer-button", attempt, token,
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
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static bool IsInsideTextEditorViewport(TestingTextEditorScrollState scroll, double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) && x >= scroll.ViewportClipLeft && y >= scroll.ViewportClipTop &&
        x < scroll.ViewportClipLeft + scroll.ViewportClipWidth && y < scroll.ViewportClipTop + scroll.ViewportClipHeight;

    private static void RequireWaylandTextEditorPointAfterClick(TestingObservation observation,
        TextEditorPointerAdmission expected, long inputSequence)
    {
        if (observation is not { Status: "ok", Window: { } window, Wayland: { KeyboardEntered: true } wayland,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } || window.Id != expected.Window.Id || !window.KeyboardFocused ||
            window.InputBlocked || wayland.SurfaceId != expected.Wayland.SurfaceId ||
            wayland.Geometry != expected.Wayland.Geometry || wayland.InputSequence != inputSequence ||
            element.Id != expected.Element.Id || element.HitX != expected.X || element.HitY != expected.Y ||
            scroll.ElementIdentity != expected.Identity || scroll.ElementAttachment != expected.Attachment ||
            !SameTextEditorViewportGeometry(scroll, expected.Scroll))
            throw new InvalidOperationException("The exact TextEditor hit changed after the first click; no second click was sent.");
    }

    private static void RequireWaylandTextEditorSelectionPoint(TestingObservation observation,
        TextEditorPointerAdmission expected, TestingTextEditorSelectionContinuation continuation, double x, double y)
    {
        if (observation is not { Status: "ok", Window: { } window,
                Wayland: { KeyboardEntered: true } wayland,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { SelectionContinuationAdmitted: true } scroll } ||
            window.Id != expected.Window.Id || !window.KeyboardFocused || !window.InputBlocked ||
            wayland.SurfaceId != expected.Wayland.SurfaceId || wayland.Geometry != expected.Wayland.Geometry ||
            window.PointerX != x || window.PointerY != y || element.Id != expected.Element.Id ||
            element.HitX != x || element.HitY != y || scroll.ElementIdentity != continuation.ElementIdentity ||
            scroll.SelectionGestureGeneration != continuation.GestureGeneration ||
            scroll.ElementAttachment != continuation.ElementAttachment || scroll.ContentRevision != continuation.ContentRevision ||
            scroll.LayoutRevision != continuation.LayoutRevision || !SameTextEditorViewportGeometry(scroll, expected.Scroll))
            throw new InvalidOperationException("The exact TextEditor or captured selection point changed during the Wayland drag.");
    }
}
