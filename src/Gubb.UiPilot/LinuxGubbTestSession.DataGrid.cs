using System.Diagnostics;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    private static readonly TimeSpan DataGridDoubleClickInterval = TimeSpan.FromMilliseconds(500);

    protected override async Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell,
        string text, ActionAttempt attempt, CancellationToken token)
    {
        LatinKeyAdmission initial = await ReadLatinKeyAdmissionAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (initial.Keyboard.CapsLock)
            throw new NotSupportedException("Latin key input requires Caps Lock to be off.");
        KeyStroke[] strokes = ResolveText(text, initial.Keyboard);
        if (strokes.Length == 0) return;
        if (strokes.Any(stroke => stroke.Shift))
            _ = ResolveModifierCode(initial.Keyboard, 0xFFE1);

        LatinKeyAdmission current = await ReadLatinKeyAdmissionAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (!SameLatinKeyAdmission(initial, current) || current.Keyboard.CapsLock ||
            !ResolveText(text, current.Keyboard).SequenceEqual(strokes))
            throw new InvalidOperationException("The DataGrid draft, keyboard mapping or focus changed during key admission.");

        var confirmedEvents = new List<GubbTestWaylandEvent>();
        for (int index = 0; index < strokes.Length; index++)
        {
            LatinKeyAdmission admission = index == 0
                ? current
                : await ReadLatinKeyAdmissionAsync(id, cell, attempt, token).ConfigureAwait(false);
            if (admission.Keyboard.CapsLock)
                throw new NotSupportedException("Latin key input requires Caps Lock to remain off.");

            KeyStroke stroke = ResolveText(text[index].ToString(), admission.Keyboard)[0];
            if (stroke != strokes[index])
                throw new InvalidOperationException("The active Wayland keymap changed during DataGrid text input; no further character was sent.");
            await SendKeyStrokeAsync(admission.Wayland, stroke, null, confirmedEvents,
                "local Linux DataGrid Latin key", attempt, token).ConfigureAwait(false);
        }
    }

    private async Task<LatinKeyAdmission> ReadLatinKeyAdmissionAsync(string id,
        GubbTestDataGridCellLocator target, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            Update(attempt, step => step with { Phase = "observe focused Wayland DataGrid draft" });
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                DataGridProtocol = TestingProtocol.DataGridProtocolName,
                DataGridCells = [new TestingDataGridCellRequest(target.Row, target.Column)],
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
            }, attempt, token, recordText: false).ConfigureAwait(false);
            if (observation.DataGridProtocol != TestingProtocol.DataGridProtocolName)
                throw new NotSupportedException("The application host does not support the DataGrid testing protocol.");
            if (observation.Status == "ok" && observation.Wayland?.Keyboard is null)
                throw new NotSupportedException("The application host does not expose the active Wayland keymap for guarded DataGrid input.");
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation.Status != "ok" || observation.Window is not
                { Host: "Wayland", Handle: 0, InputBlocked: false, KeyboardFocused: true } window ||
                observation.Wayland is not { KeyboardEntered: true, Keyboard: { } keyboard } wayland ||
                observation.Element is not { Kind: "DataGrid", Enabled: true, Visible: true } element ||
                element.Id != id || observation.DataGrid is not { } rawState)
                throw new InvalidOperationException("Latin key input requires an unblocked, focused Wayland DataGrid observation with its active keymap.");
            if (keyboard.Shift || keyboard.Control || keyboard.Alt || keyboard.Super || keyboard.LevelThree)
                throw new InvalidOperationException("The Wayland keyboard has a held modifier; no DataGrid key was sent.");

            GubbTestDataGridState state = ToPublicDataGridState(id, window.Id, rawState);
            if (window.Id != target.WindowId || state.SessionIdentity != target.SessionIdentity ||
                state.GridIdentity != target.GridIdentity || state.GridAttachment != target.GridAttachment ||
                state.RowGeneration != target.RowGeneration)
                throw new InvalidOperationException("The DataGrid cell or editor identity changed before Latin key input.");

            GubbTestDataGridCell targetCell = RequireEditableDataGridDraft(state, target);

            return new LatinKeyAdmission(window, state, targetCell, wayland, keyboard);
        }
    }

    private static bool SameLatinKeyAdmission(LatinKeyAdmission first, LatinKeyAdmission second) =>
        SameDataGridWindow(first.Window, second.Window) &&
        first.State.SessionIdentity == second.State.SessionIdentity && first.State.WindowId == second.State.WindowId &&
        first.State.GridIdentity == second.State.GridIdentity && first.State.GridAttachment == second.State.GridAttachment &&
        first.State.RowGeneration == second.State.RowGeneration && first.State.DraftCell == second.State.DraftCell &&
        first.State.DraftText == second.State.DraftText && first.State.DraftEditorFocused == second.State.DraftEditorFocused &&
        first.State.DraftParked == second.State.DraftParked && first.Cell == second.Cell;

    private readonly record struct LatinKeyAdmission(TestingWindow Window, GubbTestDataGridState State,
        GubbTestDataGridCell Cell, TestingWaylandObservation Wayland, TestingWaylandKeyboardState Keyboard);

    private async Task ClickDataGridCellAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        GridPointerAdmission admission = await PrepareGridPointerAsync(id, cell, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "local Linux DataGrid cell click" });
        GubbTestWaylandInput evidence = new("unconfirmed", admission.Wayland.InputSequence, 0x110,
            ToEvent(admission.Motion), []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(admission.Wayland);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = admission.InputPoint;
            Update(attempt, step => step with { WaylandInput = evidence });
        }

        await ConfirmGridButtonPairAsync(id, cell, admission, evidence, attempt, token,
            requireCellAfterClick: false).ConfigureAwait(false);
    }

    protected override async Task DoubleClickDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        GridPointerAdmission first = await PrepareGridPointerAsync(id, cell, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "first local Linux DataGrid click pair" });
        GubbTestWaylandInput firstEvidence = new("unconfirmed", first.Wayland.InputSequence, 0x110,
            ToEvent(first.Motion), []);
        long firstPairStarted;
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(first.Wayland);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            firstPairStarted = Stopwatch.GetTimestamp();
            _lastPointer = first.InputPoint;
            Update(attempt, step => step with { WaylandInput = firstEvidence });
        }
        uint firstDownTime = await ConfirmGridButtonPairAsync(id, cell, first, firstEvidence, attempt, token)
            .ConfigureAwait(false);

        TimeSpan remaining = DataGridDoubleClickInterval - Stopwatch.GetElapsedTime(firstPairStarted);
        if (remaining <= TimeSpan.Zero)
            throw new InvalidOperationException("The DataGrid double-click interval expired before second-cell admission.");

        using var admissionDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        admissionDeadline.CancelAfter(remaining);
        GridPointerAdmission second;
        try
        {
            second = await RecheckGridPointerAsync(id, cell, first, attempt, admissionDeadline.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested &&
            Stopwatch.GetElapsedTime(firstPairStarted) >= DataGridDoubleClickInterval)
        {
            throw new InvalidOperationException("The DataGrid double-click interval expired during second-cell admission.");
        }

        if (Stopwatch.GetElapsedTime(firstPairStarted) > DataGridDoubleClickInterval ||
            !SameGridCellGeometry(first.Action, second.Action) || !SameGridWindow(first.Window, second.Window) ||
            first.Wayland.Geometry != second.Wayland.Geometry)
            throw new InvalidOperationException("The DataGrid cell, owning window or hit geometry changed between click pairs.");

        Update(attempt, step => step with { Phase = "second local Linux DataGrid click pair" });
        GubbTestWaylandInput secondEvidence = new("unconfirmed", second.Wayland.InputSequence, 0x110,
            ToEvent(second.Motion), []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(second.Wayland);
            if (Stopwatch.GetElapsedTime(firstPairStarted) > DataGridDoubleClickInterval)
                throw new InvalidOperationException("The DataGrid double-click interval expired before the second click pair.");
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { WaylandInput = secondEvidence });
        }
        uint secondDownTime = await ConfirmGridButtonPairAsync(id, cell, second, secondEvidence, attempt, token,
            requireCellAfterClick: false)
            .ConfigureAwait(false);
        if (unchecked(secondDownTime - firstDownTime) > (uint)DataGridDoubleClickInterval.TotalMilliseconds)
            throw new InvalidOperationException("The delivered DataGrid click pairs exceeded the Wayland double-click interval.");
    }

    protected override async Task WheelDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestDataGridWheelAxis axis, int detents, ActionAttempt attempt, CancellationToken token)
    {
        GridPointerAdmission admission = await PrepareGridPointerAsync(id, cell, attempt, token).ConfigureAwait(false);
        int axisCode = axis == GubbTestDataGridWheelAxis.Horizontal ? 1 : 0;
        Update(attempt, step => step with { Phase = $"local Linux {axis.ToString().ToLowerInvariant()} DataGrid wheel" });
        var evidence = new GubbTestWaylandInput("unconfirmed", admission.Wayland.InputSequence,
            checked((uint)axisCode), ToEvent(admission.Motion), []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(admission.Wayland);
            input.Wheel(axis == GubbTestDataGridWheelAxis.Horizontal, detents,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = admission.InputPoint;
            Update(attempt, step => step with { WaylandInput = evidence });
        }

        await ConfirmGridWheelAsync(admission, axisCode, detents, evidence, attempt, token).ConfigureAwait(false);
    }

    protected override async Task<double> WheelElementCoreAsync(string id, GubbTestWheelAxis axis, int amount,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation selected = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { } window, Wayland: { } wayland,
                Element: { Enabled: true, Visible: true, HitX: double hitX, HitY: double hitY } element } ||
            element.Id != id || !double.IsFinite(hitX) || !double.IsFinite(hitY))
            throw new InvalidOperationException("The selected Wayland element has no current eligible hit point.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        selected = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { } currentWindow, Wayland: { } currentWayland,
                Element: { Enabled: true, Visible: true, HitX: double currentHitX, HitY: double currentHitY } currentElement } ||
            currentElement.Id != id || currentWindow.Id != window.Id)
            throw new InvalidOperationException("The selected Wayland element or owning window changed during pointer calibration.");

        (int inputX, int inputY) = map.ToInput(currentHitX, currentHitY, currentWayland.Geometry);
        (TestingObservation before, double actualX, double actualY, TestingWaylandInputReceipt motion) =
            await ConfirmPointerTargetAsync(id, currentElement, currentHitX, currentHitY, currentWindow,
                currentWayland, attempt, token, inputX, inputY, null, null, null).ConfigureAwait(false);
        TestingWaylandObservation baseline = before.Wayland!;
        if (motion.FixedX is null || motion.FixedY is null)
            throw new InvalidDataException("The admitted Wayland wheel point has no fixed-point surface coordinates.");
        int axisCode = axis == GubbTestWheelAxis.Vertical ? 0 : 1;
        GubbTestWaylandInput evidence = new("unconfirmed", baseline.InputSequence,
            checked((uint)axisCode), ToEvent(motion), []);

        Update(attempt, step => step with
        {
            Phase = $"local Linux {axis.ToString().ToLowerInvariant()} element wheel",
            LogicalHitX = actualX,
            LogicalHitY = actualY
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(baseline);
            input.Wheel(axis == GubbTestWheelAxis.Horizontal, amount,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = (inputX, inputY);
            Update(attempt, step => step with { WaylandInput = evidence });
        }

        return await ConfirmElementWheelAsync(baseline, motion, axisCode, amount, evidence, attempt, token)
            .ConfigureAwait(false);
    }

    private async Task<double> ConfirmElementWheelAsync(TestingWaylandObservation baseline,
        TestingWaylandInputReceipt motion, int axisCode, int detents, GubbTestWaylandInput evidence,
        ActionAttempt attempt, CancellationToken token)
    {
        long cursor = baseline.InputSequence;
        var events = new List<GubbTestWaylandEvent>();
        double logicalDelta = 0;
        while (events.Count == 0)
        {
            TestingObservation observed = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor },
                attempt, token).ConfigureAwait(false);
            VerifySameSurface(baseline);
            if (observed.Wayland?.Input is not { Status: "ok" })
            {
                if (observed.Status is not ("ok" or "not-ready"))
                    throw new InvalidOperationException($"Wayland wheel confirmation returned '{observed.Status}'. {observed.Detail}");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            TestingWaylandInputReceipt[] batch = ReadBatch(observed, cursor, baseline.Geometry);
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                int expectedValueSign = axisCode == 0 ? -Math.Sign(detents) : Math.Sign(detents);
                if (receipt.Kind != "pointer-axis" || receipt.Code != (uint)axisCode || receipt.Time is null ||
                    receipt.Value is not { } value || value == 0 || Math.Sign(value) != expectedValueSign ||
                    receipt.FixedX != motion.FixedX || receipt.FixedY != motion.FixedY ||
                    receipt.Serial is not null || receipt.Down is not null)
                    throw new InvalidOperationException("Wayland did not report the requested element wheel axis and direction at the admitted point.");
                events.Add(ToEvent(receipt));
                logicalDelta += value / 256d;
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = events.ToArray() } });
            }

            if (observed.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Wayland wheel confirmation returned '{observed.Status}'. {observed.Detail}");
            if (observed.Wayland is not { } wayland || wayland.SurfaceId != baseline.SurfaceId ||
                wayland.PointerEntered != true || wayland.KeyboardEntered != true)
                throw new InvalidOperationException("The pointer or keyboard left the authenticated Wayland surface during wheel delivery.");
            if (events.Count == 0)
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = events.ToArray() } });
        VerifySameSurface(baseline);
        return logicalDelta;
    }

    private async Task<GridPointerAdmission> PrepareGridPointerAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        _ = await ResolveClickAsync(id, attempt, token, dataGridCell: cell).ConfigureAwait(false);
        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation selected = await ResolveClickAsync(id, attempt, token, dataGridCell: cell).ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false } window,
            Wayland: { KeyboardEntered: true } wayland, Element: { Enabled: true, Visible: true } element,
            DataGrid: { Action: { Admitted: true, Geometry: { HitX: { } hitX, HitY: { } hitY } } action } } ||
            window.Id != cell.WindowId || element.Id != id || !double.IsFinite(hitX) || !double.IsFinite(hitY))
            throw new InvalidOperationException("The requested DataGrid cell has no current Wayland hit admission.");

        (int x, int y) = map.ToInput(hitX, hitY, wayland.Geometry);
        wayland = await MoveAwayIfAlreadyAtAsync(x, y, wayland, attempt, token).ConfigureAwait(false);
        var (moved, motion) = await MoveAndObserveAsync(x, y, wayland, wayland.InputSequence,
            requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } currentWindow, Wayland: { } currentWayland,
                Window.PointerX: { } actualX, Window.PointerY: { } actualY } || currentWindow.Id != window.Id ||
            Math.Abs(actualX - hitX) > 1 || Math.Abs(actualY - hitY) > 1)
            throw new InvalidOperationException("The local Wayland pointer did not reach the selected DataGrid cell.");

        GridPointerAdmission initial = new(id, cell, currentWindow, currentWayland, action, (x, y), actualX, actualY, motion);
        return await RecheckGridPointerAsync(id, cell, initial, attempt, token).ConfigureAwait(false);
    }

    private async Task<GridPointerAdmission> RecheckGridPointerAsync(string id, GubbTestDataGridCellLocator cell,
        GridPointerAdmission expected, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation selected = await ResolveClickAsync(id, attempt, token, dataGridCell: cell).ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false } window,
                Wayland: { PointerEntered: true, KeyboardEntered: true } wayland,
                Element: { Enabled: true, Visible: true } element,
                DataGrid: { Action: { Admitted: true, Geometry: { HitX: { } hitX, HitY: { } hitY } } action } } ||
            !SameGridWindow(expected.Window, window) ||
            expected.Wayland.InputSequence == wayland.InputSequence && !SameDataGridWindow(expected.Window, window) ||
            element.Id != id || !SameGridCellGeometry(expected.Action, action) ||
            window.PointerX != expected.ActualX ||
            window.PointerY != expected.ActualY || Math.Abs(hitX - expected.ActualX) > 1 ||
            Math.Abs(hitY - expected.ActualY) > 1)
            throw new InvalidOperationException("The exact DataGrid cell, hit point, focus or owning window changed before input.");

        TestingObservation exact = await ObserveAsync(new TestingRequest(id, expected.ActualX, expected.ActualY)
        {
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = new TestingDataGridActionTarget(cell.GridIdentity, cell.GridAttachment,
                cell.RowGeneration, cell.RowIdentity, cell.Column, cell.Header),
            AfterInputSequence = wayland.InputSequence
        }, attempt, token).ConfigureAwait(false);
        TestingWaylandInputReceipt[] inputBatch = ReadBatch(exact, wayland.InputSequence);
        if (inputBatch.Length != 0 || exact is not { Status: "ok", Window: { } exactWindow,
                Wayland: { PointerEntered: true, KeyboardEntered: true } exactWayland,
                Element: { Enabled: true, Visible: true } exactElement,
                DataGrid: { Action: { Admitted: true } exactAction } } ||
            exactWindow.Id != expected.Window.Id || exactWindow.InputBlocked || exactWindow.PointerX != expected.ActualX ||
            exactWindow.PointerY != expected.ActualY || exactWayland.Geometry != wayland.Geometry || exactElement.Id != id ||
            !SameDataGridAction(action, exactAction))
            throw new InvalidOperationException("The exact Wayland point no longer resolves to the selected DataGrid cell.");

        VerifySameSurface(wayland);
        return expected with { Window = exactWindow, Wayland = exactWayland, Action = action };
    }

    private async Task<uint> ConfirmGridButtonPairAsync(string id, GubbTestDataGridCellLocator cell,
        GridPointerAdmission admission, GubbTestWaylandInput evidence, ActionAttempt attempt, CancellationToken token,
        bool requireCellAfterClick = true)
    {
        long cursor = admission.Wayland.InputSequence;
        var events = new List<GubbTestWaylandEvent>(2);
        uint? downTime = null;
        while (events.Count < 2)
        {
            TestingObservation observed = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor }, attempt, token)
                .ConfigureAwait(false);
            if (observed.Wayland?.Input is not { Status: "ok" })
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            TestingWaylandInputReceipt[] batch = ReadBatch(observed, cursor);
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                bool isDown = events.Count == 0;
                if (receipt.Kind != "pointer-button" || receipt.Code != 0x110 || receipt.Serial is null ||
                    receipt.Time is null || receipt.Down != isDown || receipt.FixedX != admission.Motion.FixedX ||
                    receipt.FixedY != admission.Motion.FixedY || events.Count == 2)
                    throw new InvalidOperationException("Wayland did not report one exact DataGrid button down/up pair.");
                if (isDown) downTime = receipt.Time;
                events.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = events.ToArray() } });
            }
            if (observed.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Wayland DataGrid click confirmation returned '{observed.Status}'. {observed.Detail}");
            if (observed.Wayland?.PointerEntered == false || observed.Wayland?.KeyboardEntered == false)
                throw new InvalidOperationException("The Wayland pointer or keyboard left the authenticated surface during the DataGrid click.");
            if (events.Count < 2) await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        TestingWindow? finalWindow;
        TestingWaylandObservation? finalWayland;
        if (requireCellAfterClick)
        {
            TestingObservation final = await ResolveClickAsync(id, attempt, token, dataGridCell: cell).ConfigureAwait(false);
            finalWindow = final.Window;
            finalWayland = final.Wayland;
            if (finalWindow is null || !SameGridCellGeometry(admission.Action, final.DataGrid?.Action) ||
                finalWindow.PointerX != admission.ActualX || finalWindow.PointerY != admission.ActualY)
                throw new InvalidOperationException("The DataGrid click did not leave the same cell and pointer current.");
        }
        else
        {
            TestingObservation final = await ObserveAsync(new TestingRequest(), attempt, token).ConfigureAwait(false);
            finalWindow = final.Window;
            finalWayland = final.Wayland;
        }
        if (finalWindow is not { } window || window.Id != admission.Window.Id || window.InputBlocked ||
            finalWayland is not { PointerEntered: true, KeyboardEntered: true } ||
            window.PointerX != admission.ActualX || window.PointerY != admission.ActualY)
            throw new InvalidOperationException("The DataGrid click lost its authenticated window or pointer after input.");

        Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = events.ToArray() } });
        return downTime!.Value;
    }

    private async Task ConfirmGridWheelAsync(GridPointerAdmission admission, int axisCode, int detents,
        GubbTestWaylandInput evidence, ActionAttempt attempt, CancellationToken token)
    {
        long cursor = admission.Wayland.InputSequence;
        var events = new List<GubbTestWaylandEvent>();
        while (events.Count == 0)
        {
            TestingObservation observed = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor }, attempt, token)
                .ConfigureAwait(false);
            if (observed.Wayland?.Input is not { Status: "ok" })
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            TestingWaylandInputReceipt[] batch = ReadBatch(observed, cursor);
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                if (receipt.Kind != "pointer-axis" || receipt.Code != (uint)axisCode || receipt.Time is null ||
                    receipt.Value is not { } value || value == 0 ||
                    Math.Sign(value) != (axisCode == 0 ? -Math.Sign(detents) : Math.Sign(detents)) ||
                    receipt.FixedX != admission.Motion.FixedX || receipt.FixedY != admission.Motion.FixedY ||
                    receipt.Serial is not null || receipt.Down is not null)
                    throw new InvalidOperationException("Wayland did not report the requested DataGrid wheel axis and direction.");
                events.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = events.ToArray() } });
            }
            if (observed.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Wayland DataGrid wheel confirmation returned '{observed.Status}'. {observed.Detail}");
            if (observed.Wayland?.PointerEntered == false || observed.Wayland?.KeyboardEntered == false)
                throw new InvalidOperationException("The Wayland pointer or keyboard left the authenticated surface during the DataGrid wheel.");
            if (events.Count == 0) await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = events.ToArray() } });
    }

    private static bool SameGridCellGeometry(TestingDataGridActionAdmission? first,
        TestingDataGridActionAdmission? second)
    {
        if (first is not { Status: "ok", Admitted: true } a || second is not { Status: "ok", Admitted: true } b ||
            a.GridIdentity != b.GridIdentity || a.GridAttachment != b.GridAttachment ||
            a.RowGeneration != b.RowGeneration || a.RowIdentity != b.RowIdentity || a.Row != b.Row ||
            a.Column != b.Column || a.Header != b.Header ||
            a.Geometry is not { } left || b.Geometry is not { } right)
            return false;

        return left.ElementAttachment == right.ElementAttachment && left.Left == right.Left && left.Top == right.Top &&
            left.Width == right.Width && left.Height == right.Height && left.ClipLeft == right.ClipLeft &&
            left.ClipTop == right.ClipTop && left.ClipWidth == right.ClipWidth && left.ClipHeight == right.ClipHeight &&
            left.HitX == right.HitX && left.HitY == right.HitY;
    }

    private static bool SameGridWindow(TestingWindow first, TestingWindow second) =>
        first.Id == second.Id && first.Handle == second.Handle && first.Host == second.Host &&
        first.Renderer == second.Renderer && first.Frame == second.Frame && first.Title == second.Title &&
        first.Scale == second.Scale && first.ContentX == second.ContentX && first.ContentY == second.ContentY &&
        first.ContentWidth == second.ContentWidth && first.ContentHeight == second.ContentHeight &&
        first.PixelWidth == second.PixelWidth && first.PixelHeight == second.PixelHeight;

    private sealed record GridPointerAdmission(string Id, GubbTestDataGridCellLocator Cell, TestingWindow Window,
        TestingWaylandObservation Wayland, TestingDataGridActionAdmission Action, (int X, int Y) InputPoint,
        double ActualX, double ActualY, TestingWaylandInputReceipt Motion);
}
