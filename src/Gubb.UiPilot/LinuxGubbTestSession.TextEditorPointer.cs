using Gubb.UiPilot.Protocol;
using System.Runtime.ExceptionServices;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    protected override async Task MiddleClickTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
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
            exactWindow.Id != admission.Window.Id || exactWindow.PointerX != pointerX || exactWindow.PointerY != pointerY ||
            exactWindow.InputBlocked || exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or pointer changed before the TextEditor middle click.");

        TestingObservation exactTarget = await ObserveWaylandTextEditorPointAsync(id, admission.X, admission.Y,
            attempt, token).ConfigureAwait(false);
        RequireWaylandTextEditorPoint(exactTarget, admission, requireInputSequence: movedWayland.InputSequence);

        var confirmedEvents = new List<GubbTestWaylandEvent>();
        var evidence = new GubbTestWaylandInput("unconfirmed", movedWayland.InputSequence, 0x112, ToEvent(motion), []);
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "local Linux TextEditor middle button down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(movedWayland);
                input.MiddleButtonDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(movedWayland, pointerX, pointerY, evidence, "pointer-button", attempt, token,
                [(0x112, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);

            TestingWaylandObservation currentWayland = _wayland ?? movedWayland;
            evidence = evidence with { AfterSequence = currentWayland.InputSequence };
            Update(attempt, step => step with { Phase = "local Linux TextEditor middle button up" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(currentWayland);
                input.MiddleButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
            await ConfirmInputAsync(currentWayland, null, null, evidence, "pointer-button", attempt, token,
                [(0x112, false)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (input.IsMiddleButtonDown)
            {
                try
                {
                    lock (InputGate)
                        input.MiddleButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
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

    protected override async Task MovePointerWithinTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token)
    {
        TextEditorPointerAdmission admission = await AdmitWaylandTextEditorPointAsync(id, x, y, editorRelative,
            attempt, token).ConfigureAwait(false);
        PointerMap map = admission.Map ?? throw new InvalidOperationException("The TextEditor pointer map was not retained after calibration.");
        (int inputX, int inputY) = map.ToInput(admission.X, admission.Y, admission.Wayland.Geometry);
        (TestingObservation moved, _) = await MoveAndObserveAsync(inputX, inputY,
            admission.Wayland, admission.Wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { Id: var windowId, PointerX: { } pointerX, PointerY: { } pointerY },
                Wayland: { } movedWayland } || windowId != admission.Window.Id ||
            Math.Abs(pointerX - admission.X) > 1 || Math.Abs(pointerY - admission.Y) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted TextEditor point.");

        TestingObservation exactInput = await ObserveAsync(new TestingRequest { AfterInputSequence = movedWayland.InputSequence },
            attempt, token).ConfigureAwait(false);
        if (ReadBatch(exactInput, movedWayland.InputSequence).Length != 0 ||
            exactInput is not { Status: "ok", Window: { } exactWindow, Wayland: { } exactWayland } ||
            exactWindow.Id != admission.Window.Id || exactWindow.PointerX != pointerX || exactWindow.PointerY != pointerY ||
            exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or pointer changed during TextEditor pointer movement.");
        TestingObservation exactTarget = await ObserveWaylandTextEditorPointAsync(id, admission.X, admission.Y,
            attempt, token).ConfigureAwait(false);
        RequireWaylandTextEditorPoint(exactTarget, admission, requireInputSequence: movedWayland.InputSequence,
            allowBlocked: true, allowScrollChange: true);
    }

    private async Task<TextEditorPointerAdmission> AdmitWaylandTextEditorPointAsync(string id, double x, double y,
        bool editorRelative, ActionAttempt attempt, CancellationToken token)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentOutOfRangeException(nameof(x));
        TestingObservation initial = await ObserveWaylandTextEditorPointAsync(id, null, null, attempt, token).ConfigureAwait(false);
        TextEditorPointerAdmission before = RequireWaylandTextEditorPoint(initial, id, x, y, editorRelative);
        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation current = await ObserveWaylandTextEditorPointAsync(id,
            before.X, before.Y, attempt, token).ConfigureAwait(false);
        TextEditorPointerAdmission admission = RequireWaylandTextEditorPoint(current, before, before.X, before.Y);
        if (admission.Window.Id != before.Window.Id || admission.Wayland.SurfaceId != before.Wayland.SurfaceId ||
            admission.Wayland.Geometry != before.Wayland.Geometry || !SameTextEditorViewport(admission.Scroll, before.Scroll))
            throw new InvalidOperationException("The TextEditor or its viewport changed during Wayland pointer calibration.");
        return admission with { Map = map };
    }

    private async Task<TestingObservation> ObserveWaylandTextEditorPointAsync(string id, double? x, double? y,
        ActionAttempt attempt, CancellationToken token, TestingTextEditorSelectionContinuation? continuation = null)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id, x, y)
        {
            TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName,
            TextEditorSelectionContinuation = continuation
        }, attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
        if (observation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName)
            throw new NotSupportedException("The host does not support guarded TextEditor pointer observation.");
        return observation;
    }

    private static TextEditorPointerAdmission RequireWaylandTextEditorPoint(TestingObservation observation,
        string id, double x, double y, bool editorRelative)
    {
        if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false } window,
                Wayland: { KeyboardEntered: true } wayland, Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } ||
            element.Id != id || scroll.ElementIdentity <= 0 || scroll.ElementAttachment <= 0)
            throw new InvalidOperationException("The Wayland TextEditor is not current, enabled, visible and focused.");
        if (editorRelative)
        {
            x += scroll.ViewportLeft;
            y += scroll.ViewportTop;
        }
        if (!double.IsFinite(x) || !double.IsFinite(y) ||
            x < scroll.ViewportClipLeft || y < scroll.ViewportClipTop ||
            x >= scroll.ViewportClipLeft + scroll.ViewportClipWidth ||
            y >= scroll.ViewportClipTop + scroll.ViewportClipHeight)
            throw new InvalidOperationException("The requested point is outside the current TextEditor viewport.");
        return new(window, wayland, element, scroll.ElementIdentity, scroll.ElementAttachment, scroll, x, y, null);
    }

    private static TextEditorPointerAdmission RequireWaylandTextEditorPoint(TestingObservation observation,
        TextEditorPointerAdmission expected, double x, double y)
    {
        TextEditorPointerAdmission actual = RequireWaylandTextEditorPoint(observation, expected.Element.Id,
            x, y, editorRelative: false);
        if (actual.Window.Id != expected.Window.Id || actual.Wayland.SurfaceId != expected.Wayland.SurfaceId ||
            actual.Element.Id != expected.Element.Id || actual.Identity != expected.Identity ||
            actual.Attachment != expected.Attachment || !SameTextEditorViewport(actual.Scroll, expected.Scroll) ||
            actual.Element.HitX != x || actual.Element.HitY != y)
            throw new InvalidOperationException("The exact TextEditor target or viewport changed before pointer input.");
        return actual;
    }

    private static void RequireWaylandTextEditorPoint(TestingObservation observation, TextEditorPointerAdmission expected,
        long requireInputSequence, bool allowBlocked = false, bool allowScrollChange = false)
    {
        if (observation is not { Status: "ok", Window: { } window, Wayland: { } wayland,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } ||
            window.Id != expected.Window.Id || !window.KeyboardFocused ||
            (!allowBlocked && window.InputBlocked) || wayland.SurfaceId != expected.Wayland.SurfaceId ||
            wayland.Geometry != expected.Wayland.Geometry || wayland.InputSequence != requireInputSequence ||
            element.Id != expected.Element.Id || element.HitX != expected.X || element.HitY != expected.Y ||
            scroll.ElementIdentity != expected.Identity || scroll.ElementAttachment != expected.Attachment ||
            !(allowScrollChange
                ? SameTextEditorViewportGeometry(scroll, expected.Scroll)
                : SameTextEditorViewport(scroll, expected.Scroll)))
            throw new InvalidOperationException("The exact TextEditor target, viewport or Wayland input sequence changed before pointer input.");
    }

    private static bool SameTextEditorViewport(TestingTextEditorScrollState first, TestingTextEditorScrollState second) =>
        first.ViewportLeft == second.ViewportLeft && first.ViewportTop == second.ViewportTop &&
        first.ViewportWidth == second.ViewportWidth && first.ViewportHeight == second.ViewportHeight &&
        first.ViewportClipLeft == second.ViewportClipLeft && first.ViewportClipTop == second.ViewportClipTop &&
        first.ViewportClipWidth == second.ViewportClipWidth && first.ViewportClipHeight == second.ViewportClipHeight &&
        first.WordWrap == second.WordWrap && first.VerticalBarVisible == second.VerticalBarVisible &&
        first.HorizontalBarVisible == second.HorizontalBarVisible && first.HorizontalOffset == second.HorizontalOffset &&
        first.VerticalUpperBound == second.VerticalUpperBound && first.HorizontalUpperBound == second.HorizontalUpperBound &&
        first.VerticalTrack == second.VerticalTrack && first.VerticalThumb == second.VerticalThumb &&
        first.HorizontalTrack == second.HorizontalTrack && first.HorizontalThumb == second.HorizontalThumb &&
        first.ElementIdentity == second.ElementIdentity && first.ElementAttachment == second.ElementAttachment &&
        first.ContentRevision == second.ContentRevision && first.LayoutRevision == second.LayoutRevision;

    private static bool SameTextEditorViewportGeometry(TestingTextEditorScrollState first, TestingTextEditorScrollState second) =>
        first.ViewportLeft == second.ViewportLeft && first.ViewportTop == second.ViewportTop &&
        first.ViewportWidth == second.ViewportWidth && first.ViewportHeight == second.ViewportHeight &&
        first.ViewportClipLeft == second.ViewportClipLeft && first.ViewportClipTop == second.ViewportClipTop &&
        first.ViewportClipWidth == second.ViewportClipWidth && first.ViewportClipHeight == second.ViewportClipHeight &&
        first.WordWrap == second.WordWrap && first.VerticalBarVisible == second.VerticalBarVisible &&
        first.HorizontalBarVisible == second.HorizontalBarVisible && first.VerticalUpperBound == second.VerticalUpperBound &&
        first.HorizontalUpperBound == second.HorizontalUpperBound && first.VerticalTrack == second.VerticalTrack &&
        first.HorizontalTrack == second.HorizontalTrack && first.ElementIdentity == second.ElementIdentity &&
        first.ElementAttachment == second.ElementAttachment && first.ContentRevision == second.ContentRevision;

    private sealed record TextEditorPointerAdmission(TestingWindow Window, TestingWaylandObservation Wayland,
        TestingElement Element, long Identity, long Attachment, TestingTextEditorScrollState Scroll,
        double X, double Y, PointerMap? Map);
}
