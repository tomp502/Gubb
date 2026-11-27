using Gubb.Testing.Protocol;
using System.Diagnostics;
using static Gubb.Testing.Win32TestDesktop;

namespace Gubb.Testing;

internal sealed class WslgGubbTestSession(WslgTestRelay relay, string marker, string distribution, TimeSpan actionTimeout, CancellationToken lifetime,
    Func<string, string> clean) : GubbTestSession(actionTimeout, lifetime, clean)
{
    private const uint LeftButton = 0x110;
    private static readonly TimeSpan DataGridDoubleClickInterval = TimeSpan.FromMilliseconds(500);
    private string? _windowId;
    private uint? _surfaceId;
    private TestingObservation? _ready;
    private WslgProjection? _projection;
    internal WindowClient? Native { get; private set; }
    internal TestingWaylandObservation? Wayland => _projection?.Wayland ?? _ready?.Wayland;

    internal IReadOnlyList<GubbTestWslgProbe> Probes => _projection?.Probes.Select(probe =>
        new GubbTestWslgProbe(probe.Screen.X, probe.Screen.Y, ToEvent(probe.Motion))).ToArray() ?? [];

    internal override async Task WaitForReadyAsync(CancellationToken token)
    {
        while (true)
        {
            TestingObservation ready = await ObserveAsync(new TestingRequest(), null, token).ConfigureAwait(false);
            if (ready is { Status: "ok", Window: { } window, Wayland: not null } && WslgProjection.FindVisible(marker, distribution) is { } native)
            {
                SaveWindowInfo(window, native.Handle, native.ProcessId);
                _ready = ready;
                Native = native;
                return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    internal void RequestProjectedClose()
    {
        if (Native is not { } original || WslgProjection.FindVisible(marker, distribution) is not { } current ||
            original.Handle != current.Handle || original.ProcessId != current.ProcessId || original.ThreadId != current.ThreadId)
            throw new InvalidOperationException("The exact-marker WSLg projection is unavailable for WM_CLOSE.");
        RequestClose(current.Handle, current.ProcessId);
    }

    protected override Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token) => relay.ObserveAsync(request, token);

    protected override void ObserveWindow(TestingRequest request, TestingObservation observation)
    {
        if (observation.Wayland is { } wayland)
        {
            if (wayland.SurfaceId == 0 || (_surfaceId is uint original && wayland.SurfaceId != original) ||
                wayland.Marker != marker || wayland.RequestedTitle != marker || wayland.TitleRevision != 0)
                throw new InvalidOperationException("The reported Wayland surface or exact launch marker changed.");
            _surfaceId = wayland.SurfaceId;
        }
        if (observation.Window is not { } window) return;
        if (observation.Wayland is null || window.Host is not ("Wayland" or "WSLg") || window.Handle != 0 ||
            (_windowId is { } originalId && window.Id != originalId))
            throw new InvalidOperationException("The observation does not belong to the bound Wayland window.");
        _windowId = window.Id;
        if (Native is { } native) SaveWindowInfo(window, native.Handle, native.ProcessId);
    }

    protected override async Task ClickAsync(string id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null)
    {
        if (dialogPart == "PromptAction")
            throw new NotSupportedException("In-client prompt action input is currently supported only on Win32.");
        WslgProjection projection = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation selected = await ResolveClickAsync(id, attempt, token, dataGridCell: dataGridCell).ConfigureAwait(false);
        if (requireMenuHeader && (selected.Element is not { MenuBarHeader: true } selectedHeader ||
            selectedHeader.MenuBarRegistrationId != expectedMenuRegistrationId ||
            selectedHeader.MenuBarAttachment != expectedMenuAttachment))
            throw new InvalidOperationException("The exact click target is no longer a registered menu-bar header.");
        Update(attempt, step => step with { Phase = "confirm projected click point" });
        TestingRequest? exactRequestBase = dataGridCell is null ? null : new TestingRequest(id)
        {
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = new TestingDataGridActionTarget(dataGridCell.GridIdentity,
                dataGridCell.GridAttachment, dataGridCell.RowGeneration, dataGridCell.RowIdentity,
                dataGridCell.Column, dataGridCell.Header)
        };
        WslgConfirmedClick point = await projection.ConfirmClickAsync(id, selected,
            (request, deadline) => ObserveAsync(request, attempt, deadline), MoveProjectedPointer, token,
            exactRequestBase).ConfigureAwait(false);
        if (requireMenuHeader && (point.Observation.Element is not { MenuBarHeader: true } pointHeader ||
            pointHeader.MenuBarRegistrationId != expectedMenuRegistrationId ||
            pointHeader.MenuBarAttachment != expectedMenuAttachment))
            throw new InvalidOperationException("The confirmed projected hit is no longer a registered menu-bar header.");
        if (dataGridCell is not null &&
            (selected.DataGrid?.Action is not { } selectedAction || point.Observation.DataGrid?.Action is not { } exactAction ||
             !SameDataGridAction(selectedAction, exactAction) || selected.Window is not { } selectedWindow ||
             point.Observation.Window is not { } currentWindow || !SameDataGridWindow(selectedWindow, currentWindow)))
            throw new InvalidOperationException("The DataGrid row, column, layout, or actual hit changed before projected insertion; no click was sent.");
        var before = point.Observation.Wayland!;
        var evidence = new GubbTestWaylandInput("unconfirmed", before.InputSequence, LeftButton, ToEvent(point.Motion), []);
        Update(attempt, step => step with
        {
            Phase = "native projected click", LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            token.ThrowIfCancellationRequested();
            Click(projection.Native.Handle, projection.Native.ProcessId, point.Screen,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }
        await ConfirmInputAsync(projection, before, evidence, "pointer-button", point, attempt, token,
            expectedMenuHeaderId: requireMenuHeader && selected.Element is { MenuBarHeader: true } ? id : null,
            expectedMenuRegistrationId: expectedMenuRegistrationId, expectedMenuAttachment: expectedMenuAttachment).ConfigureAwait(false);
    }

    protected override async Task WheelDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestDataGridWheelAxis axis, int detents, ActionAttempt attempt, CancellationToken token)
    {
        if (axis != GubbTestDataGridWheelAxis.Vertical || detents != -1)
            throw new NotSupportedException("WSLg DataGrid wheel input currently accepts one downward vertical detent only; no native input was sent.");

        TestingDataGridState beforeState = await ObserveDataGridForWheelAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (beforeState is not { Enabled: true, Visible: true } ||
            beforeState.GridIdentity != cell.GridIdentity || beforeState.GridAttachment != cell.GridAttachment ||
            beforeState.RowGeneration != cell.RowGeneration ||
            beforeState.Cells.SingleOrDefault(candidate => candidate.Row == cell.Row && candidate.Column == cell.Column) is not
                { RowIdentity: var beforeRowIdentity, Visible: true, Enabled: true, Geometry: { HitX: not null, HitY: not null } } ||
            beforeRowIdentity != cell.RowIdentity)
            throw new InvalidOperationException("The DataGrid cell is stale, clipped, disabled, or no longer visible; no native input was sent.");

        WslgProjection projection = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation selected = await ResolveClickAsync(id, attempt, token, dataGridCell: cell).ConfigureAwait(false);
        TestingRequest exactRequestBase = new(id)
        {
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = new TestingDataGridActionTarget(cell.GridIdentity, cell.GridAttachment,
                cell.RowGeneration, cell.RowIdentity, cell.Column, cell.Header)
        };
        WslgConfirmedClick point = await projection.ConfirmClickAsync(id, selected,
            (request, deadline) => ObserveAsync(request, attempt, deadline), MoveProjectedPointer, token,
            exactRequestBase).ConfigureAwait(false);
        if (selected.DataGrid?.Action is not { } selectedAction ||
            point.Observation.DataGrid?.Action is not { } exactAction ||
            !SameDataGridAction(selectedAction, exactAction) || selected.Window is not { } selectedWindow ||
            point.Observation.Window is not { } currentWindow || !SameDataGridWindow(selectedWindow, currentWindow) ||
            exactAction is not { Status: "ok", Admitted: true } ||
            exactAction.GridIdentity != cell.GridIdentity || exactAction.GridAttachment != cell.GridAttachment ||
            exactAction.RowGeneration != cell.RowGeneration || exactAction.RowIdentity != cell.RowIdentity ||
            exactAction.Row != cell.Row || exactAction.Column != cell.Column || exactAction.Header != cell.Header)
            throw new InvalidOperationException("The exact visible DataGrid cell, layout, or WSLg window changed before wheel insertion; no native input was sent.");

        TestingDataGridState exactBeforeState = await ObserveDataGridForWheelAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (exactBeforeState.GridIdentity != beforeState.GridIdentity ||
            exactBeforeState.GridAttachment != beforeState.GridAttachment ||
            exactBeforeState.RowGeneration != beforeState.RowGeneration ||
            exactBeforeState.HorizontalOffset != beforeState.HorizontalOffset ||
            exactBeforeState.VerticalOffset != beforeState.VerticalOffset)
            throw new InvalidOperationException("The DataGrid identity or scroll offsets changed during WSLg hit admission; no native input was sent.");
        TestingRequest immediateRequest = exactRequestBase with
        {
            X = point.LogicalX,
            Y = point.LogicalY,
            AfterInputSequence = point.Observation.Wayland!.InputSequence
        };
        TestingObservation immediate = await ObserveAsync(immediateRequest, attempt, token).ConfigureAwait(false);
        projection.VerifyCurrentObservation(immediate);
        if (immediate.DataGrid?.Action is not { } immediateAction || !SameDataGridAction(exactAction, immediateAction) ||
            immediate.Window is not { } immediateWindow || point.Observation.Window is not { } pointWindow ||
            !SameDataGridWindow(pointWindow, immediateWindow) ||
            immediate is not { Status: "ok", Element: { Enabled: true, Visible: true, HitX: var exactHitX, HitY: var exactHitY } hit } ||
            hit.Id != id || exactHitX != point.LogicalX || exactHitY != point.LogicalY ||
            projection.ReadBatch(immediate, point.Observation.Wayland.InputSequence).Length != 0)
            throw new InvalidOperationException("The DataGrid cell, WSLg window, pointer, or input sequence changed during final wheel admission; no native input was sent.");
        projection.VerifyCurrentProjection();

        TestingWaylandObservation before = point.Observation.Wayland!;
        var evidence = new GubbTestWaylandInput("unconfirmed", before.InputSequence, 0, ToEvent(point.Motion), []);
        Update(attempt, step => step with
        {
            Phase = "native vertical DataGrid wheel", LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            projection.VerifyCurrentObservation(point.Observation);
            VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);
            token.ThrowIfCancellationRequested();
            Wheel(projection.Native.Handle, projection.Native.ProcessId, point.Screen, horizontal: false, detents: -1,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }

        TestingWaylandInputReceipt axisReceipt = await ConfirmDataGridAxisAsync(projection, before, point, evidence,
            attempt, token).ConfigureAwait(false);
        TestingDataGridState afterState = await ObserveDataGridForWheelAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (afterState.GridIdentity != beforeState.GridIdentity || afterState.GridAttachment != beforeState.GridAttachment ||
            afterState.RowGeneration != beforeState.RowGeneration ||
            afterState.HorizontalOffset != beforeState.HorizontalOffset ||
            afterState.VerticalOffset <= beforeState.VerticalOffset)
            throw new InvalidOperationException($"The confirmed vertical axis event (sequence {axisReceipt.Sequence}, raw value {axisReceipt.Value}) did not change only the same DataGrid's vertical offset.");
    }

    private async Task<TestingDataGridState> ObserveDataGridForWheelAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                DataGridProtocol = TestingProtocol.DataGridProtocolName,
                DataGridCells = [new TestingDataGridCellRequest(cell.Row, cell.Column)]
            }, attempt, token, allowUnsupported: true, allowAmbiguous: true, allowOverflow: true,
                recordText: false).ConfigureAwait(false);
            if (observation.DataGridProtocol != TestingProtocol.DataGridProtocolName)
                throw new NotSupportedException("The application host does not support DataGrid protocol 'gubb-data-grid-v1'.");
            if (observation.Status == "missing") throw new InvalidOperationException($"No live control has ID '{id}'.");
            if (observation.Status == "ambiguous") throw new InvalidOperationException(observation.Detail ?? $"Control ID '{id}' is duplicated.");
            if (observation.Status == "not-ready") { await Task.Delay(ObservationInterval, token).ConfigureAwait(false); continue; }
            if (observation.Status == "unsupported") throw new NotSupportedException(observation.Detail ?? "The identified control is not a DataGrid.");
            if (observation.Status == "overflow") throw new InvalidOperationException(observation.Detail ?? "The DataGrid observation exceeds its limits.");
            if (observation.Status != "ok" || observation.DataGrid is not { } state || observation.Window is not { } window)
                throw new InvalidDataException("The host omitted the requested DataGrid state or owning window.");
            if (window.Id != cell.WindowId || state.GridIdentity != cell.GridIdentity ||
                state.GridAttachment != cell.GridAttachment || state.RowGeneration != cell.RowGeneration)
                throw new InvalidOperationException("The DataGrid window, attachment, or row generation changed; no native input was sent.");
            return state;
        }
    }

    private static TestingRequest GridActionRequest(string id, GubbTestDataGridCellLocator cell) => new(id)
    {
        DataGridProtocol = TestingProtocol.DataGridProtocolName,
        DataGridActionTarget = new TestingDataGridActionTarget(cell.GridIdentity, cell.GridAttachment,
            cell.RowGeneration, cell.RowIdentity, cell.Column, cell.Header)
    };

    private static bool HasExactVisibleCell(TestingDataGridState? state, GubbTestDataGridCellLocator cell) =>
        state is { Enabled: true, Visible: true } && state.GridIdentity == cell.GridIdentity &&
        state.GridAttachment == cell.GridAttachment && state.RowGeneration == cell.RowGeneration &&
        state.Cells.SingleOrDefault(candidate => candidate.Row == cell.Row && candidate.Column == cell.Column) is
            { RowIdentity: var rowIdentity, Header: var header, Enabled: true, Visible: true,
                Geometry: { HitX: not null, HitY: not null } } && rowIdentity == cell.RowIdentity && header == cell.Header;

    private static bool IsExactAdmission(TestingDataGridActionAdmission action, GubbTestDataGridCellLocator cell) =>
        action is { Status: "ok", Admitted: true } && action.GridIdentity == cell.GridIdentity &&
        action.GridAttachment == cell.GridAttachment && action.RowGeneration == cell.RowGeneration &&
        action.RowIdentity == cell.RowIdentity && action.Row == cell.Row && action.Column == cell.Column &&
        action.Header == cell.Header && action.Geometry is { HitX: not null, HitY: not null };

    private static bool SameDoubleClickAdmission(TestingDataGridActionAdmission first,
        TestingDataGridActionAdmission second)
    {
        if (first is not { Status: "ok", Admitted: true } || second is not { Status: "ok", Admitted: true } ||
            first.GridIdentity != second.GridIdentity || first.GridAttachment != second.GridAttachment ||
            first.RowGeneration != second.RowGeneration || first.RowIdentity != second.RowIdentity ||
            first.Row != second.Row || first.Column != second.Column || first.Header != second.Header ||
            first.EditorAttachment != second.EditorAttachment ||
            first.Geometry is not { } a || second.Geometry is not { } b)
            return false;
        return a.ElementAttachment == b.ElementAttachment && a.Left == b.Left && a.Top == b.Top &&
            a.Width == b.Width && a.Height == b.Height && a.ClipLeft == b.ClipLeft && a.ClipTop == b.ClipTop &&
            a.ClipWidth == b.ClipWidth && a.ClipHeight == b.ClipHeight && a.HitX == b.HitX && a.HitY == b.HitY;
    }

    private static bool SameCellState(TestingDataGridState first, TestingDataGridState second,
        GubbTestDataGridCellLocator locator)
    {
        if (!HasExactVisibleCell(first, locator) || !HasExactVisibleCell(second, locator) ||
            first.GridIdentity != second.GridIdentity || first.GridAttachment != second.GridAttachment ||
            first.RowGeneration != second.RowGeneration || first.HorizontalOffset != second.HorizontalOffset ||
            first.VerticalOffset != second.VerticalOffset)
            return false;
        TestingDataGridCell? a = first.Cells.SingleOrDefault(candidate => candidate.Row == locator.Row && candidate.Column == locator.Column);
        TestingDataGridCell? b = second.Cells.SingleOrDefault(candidate => candidate.Row == locator.Row && candidate.Column == locator.Column);
        return a is not null && b is not null && a.RowIdentity == b.RowIdentity && a.Header == b.Header &&
            a.CommittedText == b.CommittedText && a.ReadOnly == b.ReadOnly && a.RowEnabled == b.RowEnabled &&
            a.ColumnEnabled == b.ColumnEnabled && a.Enabled == b.Enabled && a.Visible == b.Visible &&
            SameCellGeometry(a.Geometry, b.Geometry);
    }

    private static bool SameCellGeometry(TestingDataGridGeometry? a, TestingDataGridGeometry? b) =>
        a is not null && b is not null && a.Left == b.Left && a.Top == b.Top && a.Width == b.Width &&
        a.Height == b.Height && a.ClipLeft == b.ClipLeft && a.ClipTop == b.ClipTop &&
        a.ClipWidth == b.ClipWidth && a.ClipHeight == b.ClipHeight && a.HitX == b.HitX && a.HitY == b.HitY &&
        a.ElementAttachment == b.ElementAttachment;

    private void EnsureExactWslgTarget(WslgProjection projection)
    {
        if (WslgProjection.FindVisible(marker, distribution) != projection.Native)
            throw new InvalidOperationException("The exact-marker WSLg HWND, PID, or thread identity changed before DataGrid input.");
    }

    private Task<IReadOnlyList<GubbTestWaylandEvent>> ConfirmDataGridClickPairAsync(WslgProjection projection,
        TestingWaylandObservation before, WslgConfirmedClick point, GubbTestWaylandInput evidence,
        IReadOnlyList<GubbTestWaylandEvent> priorEvents, ActionAttempt attempt, CancellationToken token) =>
        ConfirmInputAsync(projection, before, evidence, "pointer-button", point, attempt, token,
            priorEvents: priorEvents, allowPointMotion: false);

    private async Task<TestingWaylandInputReceipt> ConfirmDataGridAxisAsync(WslgProjection projection,
        TestingWaylandObservation before, WslgConfirmedClick point, GubbTestWaylandInput evidence,
        ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "confirm Wayland vertical axis receipt" });
        long cursor = before.InputSequence;
        TestingWaylandInputReceipt? axis = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            projection.VerifyCurrentProjection();
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor }, attempt, token)
                .ConfigureAwait(false);
            projection.VerifyCurrentObservation(observation);
            TestingWaylandObservation wayland = observation.Wayland!;
            if (wayland.PointerEntered != before.PointerEntered || wayland.KeyboardEntered != before.KeyboardEntered)
                throw new InvalidOperationException("Wayland pointer or keyboard focus changed during DataGrid wheel confirmation.");
            foreach (TestingWaylandInputReceipt receipt in projection.ReadBatch(observation, cursor))
            {
                if (receipt is not { Kind: "pointer-axis", Code: 0, Time: not null, Value: > 0 } ||
                    !IsConfirmedPoint(receipt, point) || axis is not null)
                    throw new InvalidOperationException("Wayland did not return one positive signed vertical axis receipt for the downward detent at the confirmed DataGrid hit point.");
                axis = receipt;
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = [ToEvent(receipt)] } });
            }
            if (observation.Status == "ok" && axis is { } confirmed)
            {
                projection.VerifyCurrentObservation(observation);
                projection.VerifyCurrentProjection();
                VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);
                Update(attempt, step => step with
                {
                    WaylandInput = evidence with { Status = "confirmed", Events = [ToEvent(confirmed)] }
                });
                return confirmed;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Wayland axis confirmation returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel,
        int detents, ActionAttempt attempt, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Scoped file-picker wheel input is currently supported only on Win32."));

    protected override async Task DoubleClickDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingDataGridState initialState = await ObserveDataGridForWheelAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (!HasExactVisibleCell(initialState, cell))
            throw new InvalidOperationException("The requested DataGrid cell is stale, clipped, disabled, or no longer visible; no native input was sent.");

        WslgProjection projection = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation selected = await ResolveClickAsync(id, attempt, token, dataGridCell: cell).ConfigureAwait(false);
        TestingRequest target = GridActionRequest(id, cell);
        WslgConfirmedClick point = await projection.ConfirmClickAsync(id, selected,
            (request, deadline) => ObserveAsync(request, attempt, deadline), MoveProjectedPointer, token, target).ConfigureAwait(false);
        if (selected.DataGrid?.Action is not { } selectedAction || point.Observation.DataGrid?.Action is not { } firstAction ||
            !SameDataGridAction(selectedAction, firstAction) || selected.Window is not { } selectedWindow ||
            point.Observation.Window is not { } pointWindow || !SameDataGridWindow(selectedWindow, pointWindow) ||
            !IsExactAdmission(firstAction, cell))
            throw new InvalidOperationException("The exact visible DataGrid cell, layout, or WSLg window changed before the first click pair; no native input was sent.");

        TestingDataGridState admittedState = await ObserveDataGridForWheelAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (!SameCellState(initialState, admittedState, cell))
            throw new InvalidOperationException("The DataGrid cell identity or geometry changed during WSLg hit admission; no native input was sent.");
        TestingObservation immediate = await ObserveAsync(target with
        {
            X = point.LogicalX, Y = point.LogicalY, AfterInputSequence = point.Observation.Wayland!.InputSequence
        }, attempt, token).ConfigureAwait(false);
        projection.VerifyCurrentObservation(immediate);
        if (immediate.DataGrid?.Action is not { } immediateAction || !SameDoubleClickAdmission(firstAction, immediateAction) ||
            firstAction.Geometry?.HitX != point.LogicalX || firstAction.Geometry?.HitY != point.LogicalY ||
            immediate.Window is not { } immediateWindow || !SameDataGridWindow(pointWindow, immediateWindow) ||
            immediateWindow.PointerX != point.LogicalX || immediateWindow.PointerY != point.LogicalY ||
            immediate is not { Status: "ok", Element: { Enabled: true, Visible: true, HitX: var hitX, HitY: var hitY } hit } ||
            hit.Id != id || hitX != point.LogicalX || hitY != point.LogicalY ||
            projection.ReadBatch(immediate, point.Observation.Wayland.InputSequence).Length != 0)
            throw new InvalidOperationException("The DataGrid cell, WSLg window, pointer, or input sequence changed during first-pair admission; no native input was sent.");
        projection.VerifyCurrentProjection();
        EnsureExactWslgTarget(projection);
        VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);

        TestingWaylandObservation firstBefore = immediate.Wayland!;
        var firstEvidence = new GubbTestWaylandInput("unconfirmed", firstBefore.InputSequence, LeftButton,
            ToEvent(point.Motion), []);
        Update(attempt, step => step with
        {
            Phase = "first native DataGrid click pair", LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y, WaylandInput = firstEvidence
        });
        long firstPairTicks = Stopwatch.GetTimestamp();
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            EnsureExactWslgTarget(projection);
            projection.VerifyCurrentObservation(immediate);
            VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);
            token.ThrowIfCancellationRequested();
            Click(projection.Native.Handle, projection.Native.ProcessId, point.Screen,
                (attempted, inserted) => RecordProjectedInsertion(attempt, firstEvidence, attempted, inserted));
        }
        IReadOnlyList<GubbTestWaylandEvent> firstEvents = await ConfirmDataGridClickPairAsync(projection,
            firstBefore, point, firstEvidence, [], attempt, token).ConfigureAwait(false);

        TimeSpan remaining = DataGridDoubleClickInterval - Stopwatch.GetElapsedTime(firstPairTicks);
        if (remaining <= TimeSpan.Zero)
            throw new InvalidOperationException("The WSLg DataGrid double-click recognition interval expired before second-cell admission.");
        using var admissionDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        admissionDeadline.CancelAfter(remaining);
        TestingDataGridState secondState;
        TestingObservation second;
        try
        {
            secondState = await ObserveDataGridForWheelAsync(id, cell, attempt, admissionDeadline.Token).ConfigureAwait(false);
            second = await ObserveAsync(target with
            {
                X = point.LogicalX, Y = point.LogicalY, AfterInputSequence = firstBefore.InputSequence + 2
            }, attempt, admissionDeadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested &&
            Stopwatch.GetElapsedTime(firstPairTicks) >= DataGridDoubleClickInterval)
        {
            throw new InvalidOperationException("The WSLg DataGrid double-click recognition interval expired during second-cell admission.");
        }
        projection.VerifyCurrentObservation(second);
        if (Stopwatch.GetElapsedTime(firstPairTicks) >= DataGridDoubleClickInterval ||
            !SameCellState(initialState, secondState, cell) ||
            second.DataGrid?.Action is not { } secondAction || !SameDoubleClickAdmission(firstAction, secondAction) ||
            secondAction.Geometry?.HitX != point.LogicalX || secondAction.Geometry?.HitY != point.LogicalY ||
            second.Window is not { } secondWindow || !SameDataGridWindow(pointWindow, secondWindow) ||
            secondWindow.InputBlocked || secondWindow.KeyboardFocused != pointWindow.KeyboardFocused ||
            secondWindow.PointerX != point.LogicalX || secondWindow.PointerY != point.LogicalY ||
            second is not { Status: "ok", Element: { Enabled: true, Visible: true, HitX: var secondHitX, HitY: var secondHitY } secondHit } ||
            secondHit.Id != id || secondHitX != point.LogicalX || secondHitY != point.LogicalY ||
            second.Wayland is not { PointerEntered: true } secondWayland ||
            secondWayland.SurfaceId != firstBefore.SurfaceId || secondWayland.KeyboardEntered != firstBefore.KeyboardEntered ||
            secondWayland.InputSequence != firstBefore.InputSequence + 2 ||
            projection.ReadBatch(second, firstBefore.InputSequence + 2).Length != 0)
            throw new InvalidOperationException("The DataGrid cell, geometry, pointer, Wayland surface, or input route changed before the second click pair; the confirmed first pair was retained.");
        projection.VerifyCurrentProjection();
        EnsureExactWslgTarget(projection);
        VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);
        if (Stopwatch.GetElapsedTime(firstPairTicks) >= DataGridDoubleClickInterval)
            throw new InvalidOperationException("The WSLg DataGrid double-click recognition interval expired before second-pair insertion.");

        var secondEvidence = new GubbTestWaylandInput("unconfirmed", firstBefore.InputSequence, LeftButton,
            ToEvent(point.Motion), firstEvents.ToArray());
        Update(attempt, step => step with { Phase = "second native DataGrid click pair", WaylandInput = secondEvidence });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            EnsureExactWslgTarget(projection);
            projection.VerifyCurrentObservation(second);
            VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);
            if (Stopwatch.GetElapsedTime(firstPairTicks) >= DataGridDoubleClickInterval)
                throw new InvalidOperationException("The WSLg DataGrid double-click recognition interval expired at second-pair insertion.");
            token.ThrowIfCancellationRequested();
            Click(projection.Native.Handle, projection.Native.ProcessId, point.Screen,
                (attempted, inserted) => RecordProjectedInsertion(attempt, secondEvidence, attempted, inserted));
        }
        IReadOnlyList<GubbTestWaylandEvent> secondEvents = await ConfirmDataGridClickPairAsync(projection,
            second.Wayland!, point, secondEvidence, firstEvents, attempt, token).ConfigureAwait(false);
        GubbTestWaylandEvent[] allEvents = firstEvents.Concat(secondEvents).ToArray();
        if (allEvents.Length != 4 || allEvents[0].Down != true || allEvents[1].Down != false ||
            allEvents[2].Down != true || allEvents[3].Down != false ||
            allEvents[1].Time is not uint firstUpTime || allEvents[3].Time is not uint secondUpTime ||
            unchecked(secondUpTime - firstUpTime) > 500)
            throw new InvalidOperationException("The two confirmed WSLg click pairs did not meet the Wayland double-click time bound.");
    }

    protected override Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell,
        string text, ActionAttempt attempt, CancellationToken token) =>
        Task.FromException(new NotSupportedException("DataGrid Latin key input is not supported on WSLg until its input receipts are available."));

    protected override async Task PressAsync(GubbTestKey key, ushort code, string? dialogToken, ActionAttempt attempt, CancellationToken token)
    {
        uint evdev = key switch
        {
            GubbTestKey.Digit7 => 8,
            GubbTestKey.Enter => 28,
            GubbTestKey.Escape => 1,
            GubbTestKey.Space => throw new NotSupportedException("Gubb.Testing Space input is not supported for WSLg; no native input was sent."),
            GubbTestKey.Tab or GubbTestKey.Left or GubbTestKey.Up or GubbTestKey.Right or GubbTestKey.Down or GubbTestKey.Home or GubbTestKey.End or
                GubbTestKey.F2 or GubbTestKey.F3 or GubbTestKey.F6 or GubbTestKey.F8 =>
                throw new NotSupportedException("Gubb.Testing navigation keys are not supported for WSLg; no native input was sent."),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        WslgProjection projection = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "observe projected keyboard focus" });
        TestingWaylandObservation before;
        while (true)
        {
            projection.VerifyCurrentProjection();
            TestingObservation latest = await ObserveAsync(new TestingRequest(), attempt, token).ConfigureAwait(false);
            projection.VerifyCurrentObservation(latest);
            if (latest is { Status: "ok", Window.KeyboardFocused: true, Wayland: { KeyboardEntered: true } wayland })
            {
                before = wayland;
                break;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        var evidence = new GubbTestWaylandInput("unconfirmed", before.InputSequence, evdev, null, []);
        Update(attempt, step => step with { Phase = "native projected key press" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            token.ThrowIfCancellationRequested();
            Press(projection.Native.Handle, projection.Native.ProcessId, code,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }
        await ConfirmInputAsync(projection, before, evidence, "keyboard-key", null, attempt, token).ConfigureAwait(false);
    }

    protected override async Task PressChordAsync(GubbTestChord chord, string? dialogToken, ActionAttempt attempt, CancellationToken token)
    {
        if (chord is GubbTestChord.ShiftHome or GubbTestChord.ControlZ)
        {
            if (dialogToken is not null)
                throw new NotSupportedException("WSLg TextArea editing chords are unsupported for owned dialogs; no native input was sent.");
            await PressTextAreaEditChordAsync(chord, attempt, token).ConfigureAwait(false);
            return;
        }
        if (chord != GubbTestChord.ControlF)
            throw new NotSupportedException("Only the opted-in WSLg Ctrl+F TextEditor and notes TextArea Shift+Home/Ctrl+Z proofs are supported; no native input was sent.");
        if (dialogToken is not null)
            throw new NotSupportedException("WSLg Ctrl+F is unsupported for owned dialogs; no native input was sent.");

        WslgProjection projection = _projection ?? throw new InvalidOperationException(
            "WSLg Ctrl+F requires the already calibrated exact main-window projection; no native input was sent.");
        projection.VerifyCurrentProjection();
        if (WslgProjection.FindVisible(marker, distribution) != projection.Native)
            throw new InvalidOperationException("The exact-marker WSLg main window is not the unique native projection.");
        nint expectedLayout = QualifyCtrlFKeyboardLayout(projection.Native.Handle, projection.Native.ProcessId);

        Update(attempt, step => step with { Phase = "qualify WSLg Ctrl+F focus and keymaps" });
        TestingObservation beforeObservation = await ObserveAsync(new TestingRequest("text-editor-theme-editor"), attempt, token).ConfigureAwait(false);
        projection.VerifyCurrentObservation(beforeObservation);
        if (beforeObservation is not
            {
                Status: "ok",
                Window: { InputBlocked: false, KeyboardFocused: true } window,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true, Focused: true },
                Wayland: { KeyboardEntered: true, CtrlFKeymap: { ControlCode: 29, ControlKeysym: 0xFFE3,
                    FCode: 33, FKeysym: 0x0066, ModifiersClear: true } } wayland
            } || window.Id != projection.Window.Id || wayland.SurfaceId != projection.Wayland.SurfaceId)
            throw new NotSupportedException("WSLg Ctrl+F requires the focused fixture TextEditor, an unblocked main window, an entered Wayland keyboard surface, and the compositor's unmodified Latin Ctrl+F keymap; no native input was sent.");

        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, 29, null, []);
        Update(attempt, step => step with { Phase = "native projected Ctrl+F chord" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != projection.Native)
                throw new InvalidOperationException("The exact-marker WSLg main window changed before Ctrl+F insertion.");
            Win32TestDesktop.PressCtrlF(projection.Native.Handle, projection.Native.ProcessId, expectedLayout,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }

        Update(attempt, step => step with { Phase = "confirm ordered Wayland Ctrl+F receipts" });
        (uint Code, bool Down)[] expected = [(29, true), (33, true), (33, false), (29, false)];
        var confirmed = new List<GubbTestWaylandEvent>(expected.Length);
        long cursor = wayland.InputSequence;
        while (confirmed.Count < expected.Length)
        {
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != projection.Native)
                throw new InvalidOperationException("The exact-marker WSLg main window changed during Ctrl+F confirmation.");
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor }, attempt, token).ConfigureAwait(false);
            projection.VerifyCurrentObservation(observation);
            if (observation is not { Status: "ok", Window: { InputBlocked: false, KeyboardFocused: true } currentWindow,
                Wayland: { KeyboardEntered: true, CtrlFKeymap: { ControlCode: 29, ControlKeysym: 0xFFE3,
                    FCode: 33, FKeysym: 0x0066 } } currentWayland } || currentWindow.Id != projection.Window.Id ||
                currentWayland.SurfaceId != wayland.SurfaceId)
                throw new InvalidOperationException("The main-window focus, Wayland surface, or qualified Ctrl+F keymap changed after insertion.");
            foreach (TestingWaylandInputReceipt receipt in projection.ReadBatch(observation, cursor))
            {
                int index = confirmed.Count;
                if (index >= expected.Length || receipt.Kind != "keyboard-key" || receipt.Code != expected[index].Code ||
                    receipt.Down != expected[index].Down || receipt.Serial is null || receipt.Time is null ||
                    receipt.SurfaceId != wayland.SurfaceId)
                    throw new InvalidOperationException("Wayland did not return the ordered Ctrl-down, F-down, F-up, Ctrl-up receipts on the qualified surface.");
                confirmed.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = confirmed.ToArray() } });
            }
            if (confirmed.Count != expected.Length) await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = confirmed.ToArray() } });
    }

    protected override async Task TypeTextAsync(string id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token)
    {
        if (id != "notes" || text is not ("ab" or "x") || dialogToken is not null || dialogPart is not null || dialogLabel is not null)
            throw new NotSupportedException("WSLg text input is supported only for lowercase ab and the opted-in TextArea replacement x; no native input was sent.");

        if (text == "x")
        {
            await TypeTextAreaReplacementXAsync(attempt, token).ConfigureAwait(false);
            return;
        }

        WslgProjection projection = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        WindowClient native = projection.Native;
        projection.VerifyCurrentProjection();
        if (WslgProjection.FindVisible(marker, distribution) != native)
            throw new InvalidOperationException("The exact-marker WSLg projection changed before TextArea typing; no native input was sent.");

        Update(attempt, step => step with { Phase = "qualify WSLg TextArea focus and a/b keymaps" });
        TestingObservation beforeObservation = await ObserveAsync(new TestingRequest("notes"), attempt, token).ConfigureAwait(false);
        projection.VerifyCurrentObservation(beforeObservation);
        if (beforeObservation is not
            {
                Status: "ok",
                Window: { InputBlocked: false, KeyboardFocused: true } window,
                Element: { Id: "notes", Kind: "TextEditor", Enabled: true, Visible: true, Focused: true },
                Wayland: { KeyboardEntered: true, LatinABKeymap: { ACode: 30, AKeysym: 0x0061,
                    BCode: 48, BKeysym: 0x0062, ModifiersClear: true } } wayland
            } || window.Id != projection.Window.Id || wayland.SurfaceId != projection.Wayland.SurfaceId)
            throw new NotSupportedException("WSLg TextArea typing requires the focused notes TextEditor, an unblocked main window, an entered Wayland keyboard surface, and the compositor's unmodified Latin a/b keymap; no native input was sent.");

        nint expectedLayout = QualifyLowercaseABKeyboardLayout(native.Handle, native.ProcessId);
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, 30, null, []);
        Update(attempt, step => step with { Phase = "native projected physical a/b keys" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != native ||
                KeyboardLayoutHandle(native.Handle, native.ProcessId) != expectedLayout)
                throw new InvalidOperationException("The exact-marker WSLg target or qualified Windows keyboard layout changed before TextArea input; no native input was sent.");
            PressLowercaseAB(native.Handle, native.ProcessId, expectedLayout,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }

        Update(attempt, step => step with { Phase = "confirm ordered Wayland a/b receipts" });
        (uint Code, bool Down)[] expected = [(30, true), (30, false), (48, true), (48, false)];
        var confirmed = new List<GubbTestWaylandEvent>(expected.Length);
        long cursor = wayland.InputSequence;
        while (confirmed.Count < expected.Length)
        {
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != native)
                throw new InvalidOperationException("The exact-marker WSLg target changed during TextArea input confirmation.");
            TestingObservation observation = await ObserveAsync(new TestingRequest("notes") { AfterInputSequence = cursor }, attempt, token).ConfigureAwait(false);
            projection.VerifyCurrentObservation(observation);
            if (observation is not
                {
                    Status: "ok",
                    Window: { InputBlocked: false, KeyboardFocused: true } currentWindow,
                    Element: { Id: "notes", Kind: "TextEditor", Enabled: true, Visible: true, Focused: true },
                    Wayland: { KeyboardEntered: true, LatinABKeymap: { ACode: 30, AKeysym: 0x0061,
                        BCode: 48, BKeysym: 0x0062, ModifiersClear: true } } currentWayland
                } || currentWindow.Id != projection.Window.Id || currentWayland.SurfaceId != wayland.SurfaceId)
                throw new InvalidOperationException("The TextArea focus, Wayland surface, input admission, or qualified a/b keymap changed after insertion.");

            foreach (TestingWaylandInputReceipt receipt in projection.ReadBatch(observation, cursor))
            {
                int index = confirmed.Count;
                if (index >= expected.Length || receipt.Kind != "keyboard-key" || receipt.Code != expected[index].Code ||
                    receipt.Down != expected[index].Down || receipt.Serial is null || receipt.Time is null ||
                    receipt.SurfaceId != wayland.SurfaceId)
                    throw new InvalidOperationException("Wayland did not return the ordered physical a-down, a-up, b-down, b-up receipts on the qualified surface.");
                confirmed.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = confirmed.ToArray() } });
            }
            if (confirmed.Count != expected.Length) await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = confirmed.ToArray() } });
    }

    private async Task PressTextAreaEditChordAsync(GubbTestChord chord, ActionAttempt attempt, CancellationToken token)
    {
        WslgProjection projection = _projection ?? throw new InvalidOperationException(
            "WSLg TextArea editing requires the already calibrated exact main-window projection; no native input was sent.");
        WindowClient native = projection.Native;
        projection.VerifyCurrentProjection();
        if (WslgProjection.FindVisible(marker, distribution) != native)
            throw new InvalidOperationException("The exact-marker WSLg projection changed before TextArea editing; no native input was sent.");

        Update(attempt, step => step with { Phase = $"qualify WSLg TextArea {chord} and keymaps" });
        TestingWaylandObservation wayland = await ObserveTextAreaEditReadyAsync(projection, attempt, token).ConfigureAwait(false);
        nint expectedLayout = QualifyTextAreaEditKeyboardLayout(native.Handle, native.ProcessId);
        (uint Code, bool Down)[] expected = chord switch
        {
            GubbTestChord.ShiftHome => [(42, true), (102, true), (102, false), (42, false)],
            GubbTestChord.ControlZ => [(29, true), (44, true), (44, false), (29, false)],
            _ => throw new ArgumentOutOfRangeException(nameof(chord))
        };
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, expected[0].Code, null, []);
        Update(attempt, step => step with { Phase = $"native projected TextArea {chord}" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != native)
                throw new InvalidOperationException("The exact-marker WSLg target changed before TextArea chord insertion; no native input was sent.");
            PressTextAreaEditChord(native.Handle, native.ProcessId, expectedLayout, chord,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }
        await ConfirmTextAreaEditInputAsync(projection, wayland, expectedLayout, evidence, expected, chord.ToString(), attempt, token)
            .ConfigureAwait(false);
    }

    private async Task TypeTextAreaReplacementXAsync(ActionAttempt attempt, CancellationToken token)
    {
        WslgProjection projection = _projection ?? throw new InvalidOperationException(
            "WSLg TextArea replacement requires the already calibrated exact main-window projection; no native input was sent.");
        WindowClient native = projection.Native;
        projection.VerifyCurrentProjection();
        if (WslgProjection.FindVisible(marker, distribution) != native)
            throw new InvalidOperationException("The exact-marker WSLg projection changed before TextArea replacement; no native input was sent.");

        Update(attempt, step => step with { Phase = "qualify WSLg TextArea replacement and keymaps" });
        TestingWaylandObservation wayland = await ObserveTextAreaEditReadyAsync(projection, attempt, token).ConfigureAwait(false);
        nint expectedLayout = QualifyTextAreaEditKeyboardLayout(native.Handle, native.ProcessId);
        (uint Code, bool Down)[] expected = [(45, true), (45, false)];
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, 45, null, []);
        Update(attempt, step => step with { Phase = "native projected TextArea replacement x" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != native)
                throw new InvalidOperationException("The exact-marker WSLg target changed before TextArea replacement; no native input was sent.");
            PressTextAreaReplacementX(native.Handle, native.ProcessId, expectedLayout,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }
        await ConfirmTextAreaEditInputAsync(projection, wayland, expectedLayout, evidence, expected, "replacement x", attempt, token)
            .ConfigureAwait(false);
    }

    private async Task<TestingWaylandObservation> ObserveTextAreaEditReadyAsync(WslgProjection projection,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest("notes"), attempt, token).ConfigureAwait(false);
        projection.VerifyCurrentObservation(observation);
        if (observation is not
            {
                Status: "ok",
                Window: { InputBlocked: false, KeyboardFocused: true } window,
                Element: { Id: "notes", Kind: "TextEditor", Enabled: true, Visible: true, Focused: true },
                Wayland: { KeyboardEntered: true, TextAreaEditKeymap: { ShiftCode: 42, ShiftKeysym: 0xFFE1,
                    HomeCode: 102, HomeKeysym: 0xFF50, XCode: 45, XKeysym: 0x0078,
                    ControlCode: 29, ControlKeysym: 0xFFE3, ZCode: 44, ZKeysym: 0x007A,
                    ModifiersClear: true } } wayland
            } || window.Id != projection.Window.Id || wayland.SurfaceId != projection.Wayland.SurfaceId)
            throw new NotSupportedException("WSLg TextArea editing requires the focused notes editor, the exact entered Wayland surface, clear modifiers, and the qualified Shift+Home/x/Ctrl+Z keymap; no native input was sent.");
        return wayland;
    }

    private async Task ConfirmTextAreaEditInputAsync(WslgProjection projection, TestingWaylandObservation before,
        nint expectedLayout, GubbTestWaylandInput evidence, (uint Code, bool Down)[] expected, string action,
        ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = $"confirm ordered Wayland TextArea {action} receipts" });
        var confirmed = new List<GubbTestWaylandEvent>(expected.Length);
        long cursor = before.InputSequence;
        while (confirmed.Count < expected.Length)
        {
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != projection.Native)
                throw new InvalidOperationException("The exact-marker WSLg target changed during TextArea input confirmation.");
            if (KeyboardLayoutHandle(projection.Native.Handle, projection.Native.ProcessId) != expectedLayout)
                throw new InvalidOperationException("The Windows keyboard layout changed during TextArea input confirmation.");
            TestingObservation observation = await ObserveAsync(new TestingRequest("notes") { AfterInputSequence = cursor },
                attempt, token).ConfigureAwait(false);
            projection.VerifyCurrentObservation(observation);
            if (observation is not
                {
                    Status: "ok",
                    Window: { InputBlocked: false, KeyboardFocused: true } currentWindow,
                    Element: { Id: "notes", Kind: "TextEditor", Enabled: true, Visible: true, Focused: true },
                    Wayland: { KeyboardEntered: true, TextAreaEditKeymap: { ShiftCode: 42, ShiftKeysym: 0xFFE1,
                        HomeCode: 102, HomeKeysym: 0xFF50, XCode: 45, ControlCode: 29,
                        ControlKeysym: 0xFFE3, ZCode: 44 } } currentWayland
                } || currentWindow.Id != projection.Window.Id || currentWayland.SurfaceId != before.SurfaceId)
                throw new InvalidOperationException("The TextArea focus, exact Wayland surface, or physical-key map changed after insertion.");

            foreach (TestingWaylandInputReceipt receipt in projection.ReadBatch(observation, cursor))
            {
                int index = confirmed.Count;
                if (index >= expected.Length || receipt.Kind != "keyboard-key" || receipt.Code != expected[index].Code ||
                    receipt.Down != expected[index].Down || receipt.Serial is null || receipt.Time is null ||
                    receipt.SurfaceId != before.SurfaceId || receipt.TitleRevision != 0 ||
                    receipt.Geometry.ConfigureGeneration != before.Geometry.ConfigureGeneration)
                    throw new InvalidOperationException($"Wayland did not return the exact ordered {action} key receipts on the qualified surface.");
                confirmed.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = confirmed.ToArray() } });
            }

            if (confirmed.Count == expected.Length)
            {
                if (currentWayland.TextAreaEditKeymap is not
                    { XKeysym: 0x0078, ZKeysym: 0x007A, ModifiersClear: true })
                    throw new InvalidOperationException("Wayland did not restore the exact unmodified TextArea keymap after the ordered key release receipts.");
                Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = confirmed.ToArray() } });
                return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        WindowClient native = Native ?? throw new InvalidOperationException("The exact-marker WSLg window is unavailable.");
        WslgProjection projection = _projection ?? throw new InvalidOperationException("The exact WSLg input projection has not been verified.");
        if (WslgProjection.FindVisible(marker, distribution) != native)
            throw new InvalidOperationException("The exact-marker WSLg native target changed before Escape.");
        VerifyForeground(native.Handle, native.ProcessId);
        TestingObservation beforeObservation = await ReadMenuObservationAsync(attempt, token).ConfigureAwait(false);
        TestingWaylandObservation before = beforeObservation.Wayland ??
            throw new InvalidOperationException("The menu owner has no Wayland input receipt.");
        if (!SameMenu(beforeObservation.Menu, expected) || beforeObservation.Menu is not { EscapeAdmission: true } ||
            beforeObservation.Window is not { KeyboardFocused: true } || !before.KeyboardEntered)
            throw new InvalidOperationException("The verified menu or projected keyboard focus changed before Escape.");
        projection.VerifyCurrentProjection();
        projection.VerifyCurrentObservation(beforeObservation, requireUnblocked: false);

        var evidence = new GubbTestWaylandInput("unconfirmed", before.InputSequence, 1, null, []);
        Update(attempt, step => step with { Phase = "native projected Escape key press" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (WslgProjection.FindVisible(marker, distribution) != native) throw new InvalidOperationException("The exact-marker WSLg native target changed before Escape.");
            VerifyForeground(native.Handle, native.ProcessId);
            Press(native.Handle, native.ProcessId, 0x1B,
                (attempted, inserted) => RecordProjectedInsertion(attempt, evidence, attempted, inserted));
        }
        await ConfirmInputAsync(projection, before, evidence, "keyboard-key", null, attempt, token,
            expectedMenu: expected).ConfigureAwait(false);
    }

    protected override Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor, int detents,
        ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Registered menu wheel input is supported only on Win32; no native input was sent.");

    protected override Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId, string? exactLabel,
        GubbTestMenuRow? row, ActionAttempt attempt, CancellationToken token) =>
        Task.FromResult(GubbTestMenuActionOutcome.Unsupported);

    private static bool SameMenu(TestingMenuSnapshot? current, TestingMenuSnapshot expected) => current is not null &&
        current.HeaderId == expected.HeaderId && current.SessionVersion == expected.SessionVersion &&
        current.OperationSerial == expected.OperationSerial && current.HeaderRegistrationId == expected.HeaderRegistrationId &&
        current.HeaderAttachment == expected.HeaderAttachment && !current.HasOpenSubmenu && current.EscapeAdmission;

    private static bool SameMenuIdentity(TestingMenuSnapshot current, TestingMenuSnapshot expected) =>
        current.HeaderId == expected.HeaderId && current.SessionVersion == expected.SessionVersion &&
        current.OperationSerial == expected.OperationSerial && current.HeaderRegistrationId == expected.HeaderRegistrationId &&
        current.HeaderAttachment == expected.HeaderAttachment;

    private async Task<WslgProjection> CalibrateAsync(ActionAttempt attempt, CancellationToken token)
    {
        if (_projection is { } existing)
        {
            existing.VerifyCurrentProjection();
            return existing;
        }

        WindowClient native = Native!.Value;
        if (WslgProjection.FindVisible(marker, distribution) != native)
            throw new InvalidOperationException("The exact-marker WSLg projection changed before input.");
        await EnsureForegroundAsync(native.Handle, native.ProcessId, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "calibrate WSLg pointer motion" });
        _projection = await WslgProjection.CalibrateAsync(marker, distribution, native, _ready!,
            (request, deadline) => ObserveAsync(request, attempt, deadline), MoveProjectedPointer, token).ConfigureAwait(false);
        return _projection;
    }

    private void MoveProjectedPointer(WindowClient native, PixelPoint point, CancellationToken token)
    {
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            MovePointer(native.Handle, native.ProcessId, point);
        }
    }

    private async Task<IReadOnlyList<GubbTestWaylandEvent>> ConfirmInputAsync(WslgProjection projection, TestingWaylandObservation before, GubbTestWaylandInput evidence,
        string kind, WslgConfirmedClick? point, ActionAttempt attempt, CancellationToken token,
        string? expectedMenuHeaderId = null, TestingMenuSnapshot? expectedMenu = null,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        IReadOnlyList<GubbTestWaylandEvent>? priorEvents = null, bool allowPointMotion = true)
    {
        Update(attempt, step => step with { Phase = "confirm Wayland input receipts" });
        long cursor = before.InputSequence;
        var matching = new List<GubbTestWaylandEvent>(2);
        TestingMenuSnapshot? openedMenu = null;
        while (true)
        {
            projection.VerifyCurrentProjection();
            if (WslgProjection.FindVisible(marker, distribution) != projection.Native)
                throw new InvalidOperationException("The exact-marker WSLg native target changed during input confirmation.");
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                AfterInputSequence = cursor,
                MenuProtocol = expectedMenuHeaderId is not null || expectedMenu is not null ? "gubb-menu-v1" : null
            }, attempt, token).ConfigureAwait(false);
            if ((expectedMenuHeaderId is not null || expectedMenu is not null) && observation.MenuProtocol != "gubb-menu-v1")
                throw new NotSupportedException("The application host does not support the required menu observation protocol.");
            // A legitimate down event may temporarily give the control pointer capture.
            projection.VerifyCurrentObservation(observation, requireUnblocked: false);
            TestingWaylandObservation wayland = observation.Wayland!;
            if (wayland.PointerEntered != before.PointerEntered || wayland.KeyboardEntered != before.KeyboardEntered ||
                (kind == "keyboard-key" && observation.Window is { KeyboardFocused: false }))
                throw new InvalidOperationException("The projected Wayland input focus changed after sending input.");
            foreach (TestingWaylandInputReceipt receipt in projection.ReadBatch(observation, cursor))
            {
                if (allowPointMotion && point is not null && receipt.Kind == "pointer-motion" && IsConfirmedPoint(receipt, point))
                { cursor = receipt.Sequence; continue; }
                if (receipt.Kind != kind || receipt.Code != evidence.Code || receipt.Serial is null || receipt.Time is null ||
                    matching.Count == 2 || receipt.Down != (matching.Count == 0) ||
                    (point is not null && !IsConfirmedPoint(receipt, point)))
                    throw new InvalidOperationException("Wayland did not return one unambiguous matching input down/up pair.");
                matching.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                Update(attempt, step => step with { WaylandInput = evidence with { Events = (priorEvents ?? []).Concat(matching).ToArray() } });
            }
            if (expectedMenuHeaderId is not null && observation.Menu is { } justOpened)
            {
                if (justOpened.HeaderId != expectedMenuHeaderId || justOpened.HasOpenSubmenu ||
                    justOpened.SessionVersion <= 0 || justOpened.OperationSerial <= 0 ||
                    justOpened.HeaderRegistrationId != expectedMenuRegistrationId || justOpened.HeaderAttachment != expectedMenuAttachment ||
                    openedMenu is not null && !SameMenuIdentity(justOpened, openedMenu))
                    throw new InvalidOperationException("The click opened a different or replaced menu popup.");
                openedMenu = justOpened;
            }
            if (expectedMenu is not null && observation.Menu is { } remaining && !SameMenuIdentity(remaining, expectedMenu))
                throw new InvalidOperationException("A different menu replaced the popup during Escape.");
            if (matching.Count == 2 && observation.Status == "ok")
            {
                if (expectedMenuHeaderId is not null && openedMenu is null)
                {
                    if (observation.Window is { InputBlocked: true })
                        throw new InvalidOperationException("The projected click left input blocked without opening the expected menu.");
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (expectedMenuHeaderId is not null &&
                    (observation.Menu is not { } currentMenu || openedMenu is null || !SameMenuIdentity(currentMenu, openedMenu)))
                {
                    if (observation.Window is { InputBlocked: true })
                        throw new InvalidOperationException("The projected click left input blocked without the expected current menu.");
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (expectedMenu is not null && (observation.Menu is not null || observation.Window is not { InputBlocked: false }))
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (expectedMenuHeaderId is not null && observation.Window is { InputBlocked: true } &&
                    (observation.Menu is not { EscapeAdmission: true } admitted || openedMenu is null || !SameMenuIdentity(admitted, openedMenu)))
                    throw new InvalidOperationException("The newly opened menu is not the sole WSLg input blocker.");
                projection.VerifyCurrentObservation(observation, requireUnblocked: expectedMenuHeaderId is null);
                projection.VerifyCurrentProjection();
                if (point is not null) VerifyPointerAt(projection.Native.Handle, projection.Native.ProcessId, point.Screen);
                Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = (priorEvents ?? []).Concat(matching).ToArray() } });
                return matching.ToArray();
            }
            if (expectedMenu is not null && matching.Count == 2 && observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (expectedMenuHeaderId is not null && matching.Count == 2 && observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            bool partialClickCapture = expectedMenuHeaderId is not null && point is not null && matching.Count == 1;
            bool menuBlockAllowed = partialClickCapture || (expectedMenuHeaderId is not null && openedMenu is not null &&
                observation.Menu is { EscapeAdmission: true } current && SameMenuIdentity(current, openedMenu)) || (expectedMenu is not null &&
                observation.Menu is { } dismissing && SameMenuIdentity(dismissing, expectedMenu) && dismissing.EscapeAdmission);
            if (observation.Window is { InputBlocked: true } && !menuBlockAllowed &&
                (expectedMenuHeaderId is not null || expectedMenu is not null || matching.Count == 0))
                throw new InvalidOperationException("The projected input route became blocked before any matching receipt.");
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Input confirmation returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private void RecordProjectedInsertion(ActionAttempt attempt, GubbTestWaylandInput evidence, int attempted, int inserted)
    {
        RecordInsertion(attempt, attempted, inserted);
        if (inserted != 0) Update(attempt, step => step with { WaylandInput = evidence });
    }

    private static bool IsConfirmedPoint(TestingWaylandInputReceipt receipt, WslgConfirmedClick point) =>
        receipt.FixedX == point.Motion.FixedX && receipt.FixedY == point.Motion.FixedY &&
        receipt.ContentX == point.LogicalX + point.Observation.Wayland!.Geometry.ViewportX &&
        receipt.ContentY == point.LogicalY + point.Observation.Wayland.Geometry.ViewportY &&
        receipt.InsideNativeContent == true && receipt.InsideViewport == true;

    private static GubbTestWaylandEvent ToEvent(TestingWaylandInputReceipt receipt) =>
        new(receipt.Sequence, receipt.Kind, receipt.SurfaceId, receipt.Serial, receipt.Time, receipt.Code, receipt.Down,
            receipt.FixedX, receipt.FixedY, receipt.ContentX, receipt.ContentY, receipt.Geometry.ConfigureGeneration)
        { Value = receipt.Value };
}
