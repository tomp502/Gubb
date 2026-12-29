using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class X11GubbTestSession
{
    protected override async Task ClickComboBoxDisclosureCoreAsync(string id, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingObservation initial = await ObserveComboBoxDisclosureAsync(id, null, null, null, attempt, token)
            .ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                X11: { Geometry: { } geometry }, ComboBoxDisclosure: { } disclosure })
            throw new InvalidOperationException("The X11 ComboBox disclosure has no current admission.");

        (int rootX, int rootY) = GetRootHitPoint(window, geometry, disclosure.HitX, disclosure.HitY);
        TestingObservation motion = await MoveComboPointerToAsync(id, initial, rootX, rootY,
            blocked: false, attempt, token).ConfigureAwait(false);
        long sequence = motion.X11!.InputSequence;
        double actualX = rootX - geometry.WindowRootX - window.ContentX;
        double actualY = rootY - geometry.WindowRootY - window.ContentY;
        TestingComboBoxDisclosureTarget target = ToDisclosureTarget(disclosure, actualX, actualY);
        TestingObservation exact = await ObserveComboBoxDisclosureAsync(id, actualX, actualY,
            target, attempt, token).ConfigureAwait(false);
        if (exact is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false },
                ComboBoxDisclosure: { Action.Admitted: true } current,
                X11: { PointerRootX: var currentRootX, PointerRootY: var currentRootY } } ||
            !SameDisclosureGeometry(disclosure, current) || exact.X11.Geometry != geometry ||
            exact.X11.InputSequence != sequence || currentRootX != rootX || currentRootY != rootY)
            throw new InvalidOperationException("The exact X11 ComboBox disclosure changed before click insertion.");

        (int clickX, int clickY) = GetRootHitPoint(exact.Window!, exact.X11!.Geometry!, current.HitX, current.HitY);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        TestingX11InputReceipt[] events = await WaitForButtonClickAsync(window, geometry, clickX, clickY,
            sequence, attempt, token, openingMenu: true).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", sequence, 0x110, null, events.Select(ToEvent).ToArray()),
            Phase = "complete"
        });
    }

    protected override Task<GubbTestComboBoxPopupActionResult> ClickComboBoxPopupRowCoreAsync(
        GubbTestComboBoxPopupRow row, ActionAttempt attempt, CancellationToken token) =>
        ActOnComboRowAsync(row, 0, attempt, token);

    internal Task WheelComboRowAsync(GubbTestComboBoxOption option, int detents, CancellationToken token)
    {
        if (detents is not (-1 or 1) || !option.IsFor(this, option.Row.Id))
            throw new ArgumentException("An X11 popup wheel needs one detent and an option from this session.");

        return StartActionAsync(new GubbTestStep("wheel over X11 ComboBox option", option.Row.Id)
        {
            WheelDetents = detents
        }, async (attempt, deadline) =>
        {
            var result = await ActOnComboRowAsync(option.Row, detents, attempt, deadline).ConfigureAwait(false);
            if (!result.InputSent)
                throw new InvalidOperationException($"The ComboBox refused the wheel input. {result.Detail}");
        }, token);
    }

    private async Task<GubbTestComboBoxPopupActionResult> ActOnComboRowAsync(
        GubbTestComboBoxPopupRow row, int wheelDetents, ActionAttempt attempt, CancellationToken token)
    {
        TestingComboBoxPopupActionTarget target = ToPopupTarget(row, row.X, row.Y);
        TestingObservation initial = await ObserveComboBoxPopupAsync(row.Id, target, null, attempt, token)
            .ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: true },
                X11: { Geometry: { } geometry }, ComboBoxPopup.Action: { Admitted: true } })
            return new(false, "refused-popup-admission", initial.ComboBoxPopup?.PopupGeneration, initial.Detail);

        TestingWindow window = initial.Window!;
        (int rootX, int rootY) = GetRootHitPoint(window, geometry, row.X, row.Y);
        TestingObservation motion = await MoveComboPointerToAsync(row.Id, initial, rootX, rootY,
            blocked: true, attempt, token).ConfigureAwait(false);
        long sequence = motion.X11!.InputSequence;
        double actualX = rootX - geometry.WindowRootX - window.ContentX;
        double actualY = rootY - geometry.WindowRootY - window.ContentY;
        target = ToPopupTarget(row, actualX, actualY);
        TestingObservation exact = await ObserveComboBoxPopupAsync(row.Id, target, null, attempt, token)
            .ConfigureAwait(false);
        if (exact is not { Status: "ok", Window.KeyboardFocused: true, ComboBoxPopup.Action.Admitted: true } ||
            exact.ComboBoxPopup is not { OwnerIdentity: var owner, OwnerAttachment: var attachment,
                PopupGeneration: var generation } || owner != row.OwnerIdentity || attachment != row.OwnerAttachment ||
            generation != row.PopupGeneration ||
            exact.X11 is not { PointerRootX: var actualRootX, PointerRootY: var actualRootY } ||
            exact.X11.Geometry != geometry || exact.X11.InputSequence != sequence ||
            actualRootX != rootX || actualRootY != rootY)
            return new(false, "refused-popup-admission", exact.ComboBoxPopup?.PopupGeneration, exact.Detail);

        if (wheelDetents != 0)
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.Wheel(false, wheelDetents, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
            uint button = wheelDetents < 0 ? 5u : 4u;
            TestingX11InputReceipt wheel = await WaitForWheelReceiptAsync(window, geometry, sequence,
                rootX, rootY, button, null, null, attempt, token).ConfigureAwait(false);
            Update(attempt, step => step with
            {
                X11Input = new GubbTestX11Input("confirmed", sequence, 8, null, [ToEvent(wheel)]),
                Phase = "complete"
            });
            return new(true, "scrolled", row.PopupGeneration);
        }

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        TestingX11InputReceipt[] events = await WaitForButtonClickAsync(window, geometry, rootX, rootY,
            sequence, attempt, token, openingMenu: true).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", sequence, 0x110, null, events.Select(ToEvent).ToArray()),
            Phase = "complete"
        });
        return new(true, "clicked", row.PopupGeneration);
    }

    protected override async Task PressComboBoxPopupKeyCoreAsync(string id, long ownerIdentity,
        long ownerAttachment, long popupGeneration, GubbTestKey key, GubbTestDataGridCellLocator? gridCell,
        ActionAttempt attempt, CancellationToken token)
    {
        if (gridCell is not null)
            throw new NotSupportedException("X11 ComboBox popup keys do not support DataGrid-owned popups.");
        if (key != GubbTestKey.Escape)
            throw new NotSupportedException("X11 ComboBox popup key input currently supports Escape only.");
        TestingObservation before = await ObserveAsync(new TestingRequest(id)
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupKeyTarget = new(ownerIdentity, ownerAttachment, popupGeneration, key.ToString()),
            X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
        }, attempt, token, allowBlocked: true, allowClosed: true, recordText: false).ConfigureAwait(false);
        if (before is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: true },
                ComboBoxPopup.Action.Admitted: true, X11: { Keyboard: { } keyboard } x11 })
            throw new InvalidOperationException($"The current X11 ComboBox popup refused {key}: {before.Status}. {before.Detail}");

        RequireNoActiveModifiers(keyboard);
        ResolvedKey resolved = ResolveKey(key, keyboard);
        long afterSequence = x11.InputSequence;
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Press(resolved.Key.InputCode,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        var keyTarget = new TestingComboBoxPopupKeyTarget(ownerIdentity, ownerAttachment, popupGeneration, key.ToString());
        TestingX11InputReceipt[] events = await WaitForComboBoxEscapeAsync(id, keyTarget,
            resolved.Key, afterSequence, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", x11.InputSequence, resolved.Key.InputCode, null,
                events.Select(ToEvent).ToArray()),
            Phase = "complete"
        });
    }

    private async Task<TestingObservation> WaitForComboPointerAsync(string id, TestingX11Geometry expectedGeometry,
        int targetRootX, int targetRootY, long afterSequence, bool blocked,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                AfterInputSequence = afterSequence,
                X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
            }, attempt, token, recordText: false, allowBlocked: blocked).ConfigureAwait(false);
            if (observation.Status == "not-ready" && observation.X11 is { KeyboardFocused: true } pending &&
                pending.WindowId == nativeWindowId && pending.Geometry == expectedGeometry)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true } window,
                    X11: { Geometry: { } geometry, PointerRootX: int rootX, PointerRootY: int rootY,
                        Input: { Status: "ok" } inputBatch } } || geometry != expectedGeometry ||
                window.InputBlocked != blocked)
                throw new InvalidOperationException($"X11 ComboBox motion lost its target ({observation.Status}, blocked={observation.Window?.InputBlocked}). {observation.Detail}");
            bool moved = inputBatch.Receipts.Any(item =>
                item.Kind == "pointer-motion" && item.WindowId == nativeWindowId &&
                item.Sequence > afterSequence && MatchesPointerPixel(item, geometry, targetRootX, targetRootY));
            if (rootX == targetRootX && rootY == targetRootY && moved)
                return observation;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> MoveComboPointerToAsync(string id, TestingObservation initial,
        int targetRootX, int targetRootY, bool blocked, ActionAttempt attempt, CancellationToken token)
    {
        TestingWindow window = initial.Window!;
        TestingX11Geometry geometry = initial.X11!.Geometry!;
        long afterSequence = initial.X11.InputSequence;
        if (initial.X11.PointerRootX == targetRootX && initial.X11.PointerRootY == targetRootY)
        {
            (int awayX, int awayY) = ChooseAwayPoint(targetRootX, targetRootY,
                geometry.DisplayWidth, geometry.DisplayHeight);
            (int inputX, int inputY) = ToInputCoordinates(awayX, awayY, geometry.DisplayWidth, geometry.DisplayHeight);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.Move(inputX, inputY);
            }
            TestingObservation away = await WaitForComboPointerAsync(id, geometry, awayX, awayY,
                afterSequence, blocked, attempt, token).ConfigureAwait(false);
            afterSequence = away.X11!.InputSequence;
        }

        (int targetX, int targetY) = ToInputCoordinates(targetRootX, targetRootY,
            geometry.DisplayWidth, geometry.DisplayHeight);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Move(targetX, targetY);
        }
        return await WaitForComboPointerAsync(id, geometry, targetRootX, targetRootY,
            afterSequence, blocked, attempt, token).ConfigureAwait(false);
    }

    private async Task<TestingX11InputReceipt[]> WaitForComboBoxEscapeAsync(string id,
        TestingComboBoxPopupKeyTarget target, TestingX11KeyMapping key, long afterSequence,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                AfterInputSequence = afterSequence,
                ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
                ComboBoxPopupKeyTarget = target,
                X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
            }, attempt, token, allowBlocked: true, allowClosed: true, recordText: false).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Window: { Host: "X11", KeyboardFocused: true } window,
                    X11: { Input: { Status: "ok" } inputBatch } } || window.Id != windowId)
                throw new InvalidOperationException("The authenticated X11 window changed while Escape dismissed the ComboBox popup.");

            TestingX11InputReceipt[] events = inputBatch.Receipts.Where(receipt =>
                receipt.Kind == "keyboard-key" && receipt.WindowId == nativeWindowId &&
                receipt.InputCode == key.InputCode).ToArray();
            if (events.Length > 2)
                throw new InvalidOperationException("X11 reported extra key events during ComboBox popup dismissal.");
            if (events.Length == 2 && (events[0].Down != true || events[1].Down != false ||
                events[0].Sequence >= events[1].Sequence))
                throw new InvalidOperationException("X11 did not report a complete Escape press and release.");

            string? refusal = observation.ComboBoxPopup?.Action?.Detail;
            bool popupRetired = refusal is "popup-closed-or-replaced" or "popup-generation-mismatch";
            if (events.Length == 2 && popupRetired && !window.InputBlocked)
                return events;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ObserveComboBoxDisclosureAsync(string id,
        double? x, double? y, TestingComboBoxDisclosureTarget? target, ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(id, x, y)
        {
            ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxDisclosureTarget = target,
            X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
        }, attempt, token, allowUnsupported: true, recordText: false).ConfigureAwait(false);

    private async Task<TestingObservation> ObserveComboBoxPopupAsync(string id,
        TestingComboBoxPopupActionTarget action, TestingComboBoxPopupKeyTarget? key,
        ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(id, action.X, action.Y)
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupActionTarget = action,
            ComboBoxPopupKeyTarget = key,
            X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
        }, attempt, token, allowUnsupported: true, allowBlocked: true, allowClosed: true,
            recordText: false).ConfigureAwait(false);

    private static TestingComboBoxPopupActionTarget ToPopupTarget(GubbTestComboBoxPopupRow row, double x, double y) =>
        new(row.OwnerIdentity, row.OwnerAttachment, row.PopupGeneration, row.Index, row.Label, row.RowAttachment,
            row.Left, row.Top, row.Width, row.Height, row.ClipLeft, row.ClipTop, row.ClipWidth, row.ClipHeight,
            row.AncestorClipLeft, row.AncestorClipTop, row.AncestorClipWidth, row.AncestorClipHeight, x, y);

    private static TestingComboBoxDisclosureTarget ToDisclosureTarget(TestingComboBoxDisclosureState state,
        double x, double y) => new(state.OwnerIdentity, state.OwnerAttachment, state.ArrowAttachment,
        state.Left, state.Top, state.Width, state.Height, state.ClipLeft, state.ClipTop,
        state.ClipWidth, state.ClipHeight, state.AncestorClipLeft, state.AncestorClipTop,
        state.AncestorClipWidth, state.AncestorClipHeight, x, y);

    private static bool SameDisclosureGeometry(TestingComboBoxDisclosureState first, TestingComboBoxDisclosureState second) =>
        first.OwnerIdentity == second.OwnerIdentity && first.OwnerAttachment == second.OwnerAttachment &&
        first.ArrowAttachment == second.ArrowAttachment && first.Left == second.Left && first.Top == second.Top &&
        first.Width == second.Width && first.Height == second.Height && first.ClipLeft == second.ClipLeft &&
        first.ClipTop == second.ClipTop && first.ClipWidth == second.ClipWidth && first.ClipHeight == second.ClipHeight &&
        first.AncestorClipLeft == second.AncestorClipLeft && first.AncestorClipTop == second.AncestorClipTop &&
        first.AncestorClipWidth == second.AncestorClipWidth && first.AncestorClipHeight == second.AncestorClipHeight;
}
