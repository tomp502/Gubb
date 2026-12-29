using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class X11GubbTestSession
{
    internal Task LeaveMenuAsync(GubbTestMenuSnapshot opened, GubbTestMenuRow anchor,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(anchor);
        if (opened.HeaderId is null || opened.ObservedMenu is not { } expected)
            throw new InvalidOperationException("Leaving a menu requires an actionable registered-menu snapshot.");

        return StartActionAsync(new GubbTestStep("move away from an open X11 menu without clicking", anchor.Label),
            async (attempt, deadline) =>
            {
                TestingMenuActionTarget target = GetMenuTarget(expected, anchor);
                TestingObservation candidate = await ReadMenuActionAsync(target, null, attempt, deadline)
                    .ConfigureAwait(false);
                TestingMenuRowPlacement placement = GetVisibleMenuPlacement(candidate, expected, target);
                (TestingObservation exact, _, int rootX, int rootY) =
                    await MoveToMenuPointAsync(expected, target, placement, candidate, attempt, deadline)
                        .ConfigureAwait(false);
                if (exact.Window is not { PointerX: { } pointerX, PointerY: { } pointerY } window ||
                    pointerX != rootX - exact.X11!.Geometry!.WindowRootX - window.ContentX ||
                    pointerY != rootY - exact.X11.Geometry.WindowRootY - window.ContentY)
                    throw new InvalidOperationException("X11 did not report the exact admitted menu hover point.");

                await MovePointerToIndependentPeerCoreAsync(attempt, deadline).ConfigureAwait(false);

                TestingObservation after = await ReadMenuV2Async(attempt, deadline).ConfigureAwait(false);
                if (after is not
                    {
                        Status: "ok",
                        Window: { Host: "X11", KeyboardFocused: true, PointerX: null, PointerY: null } windowAfter,
                        X11: { KeyboardFocused: true, PointerInside: false } x11After,
                        Menu: { } currentMenu
                    } || windowAfter.Id != window.Id || windowAfter.Handle != window.Handle ||
                    x11After.WindowId != nativeWindowId || !SameMenuIdentity(currentMenu, expected) ||
                    !SameMenuPane(currentMenu, expected) || !HasMenuAnchor(currentMenu, target))
                    throw new InvalidOperationException("Leaving the X11 menu did not clear its pointer hover while preserving focus and menu identity.");

                Update(attempt, step => step with { Phase = "complete" });
            }, token);
    }

    protected override async Task<double> WheelElementCoreAsync(string id, GubbTestWheelAxis axis, int amount,
        ActionAttempt attempt, CancellationToken token)
    {
        if (axis != GubbTestWheelAxis.Vertical || amount is not (-1 or 1))
            throw new NotSupportedException("The focused X11 wheel route supports one vertical detent in either direction.");

        var (window, geometry, motion, _) = await MoveToElementAsync(id, attempt, token).ConfigureAwait(false);
        if (motion.RootX is not { } rootX || motion.RootY is not { } rootY)
            throw new InvalidOperationException("The X11 pointer movement did not report its root coordinates.");

        double actualHitX = rootX - geometry.WindowRootX - window.ContentX;
        double actualHitY = rootY - geometry.WindowRootY - window.ContentY;
        TestingObservation before = await ObserveTargetAsync(new TestingRequest(id, actualHitX, actualHitY),
            attempt, token, recordText: false).ConfigureAwait(false);
        if (before is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } currentWindow,
                Element: { Enabled: true, Visible: true, HitX: { } hitX, HitY: { } hitY } element,
                X11: { WindowId: var currentWindowId, Geometry: { } currentGeometry, PointerRootX: { } currentX,
                    PointerRootY: { } currentY } x11 } ||
            element.Id != id || currentWindow.Id != window.Id || currentWindow.Handle != window.Handle ||
            currentWindowId != nativeWindowId || currentGeometry != geometry || currentX != rootX || currentY != rootY ||
            hitX != actualHitX || hitY != actualHitY)
            throw new InvalidOperationException("The authenticated X11 control or pointer changed before wheel input.");

        uint expectedButton = amount < 0 ? 5u : 4u;
        Update(attempt, step => step with
        {
            Phase = "insert one X11 control wheel event",
            LogicalHitX = hitX,
            LogicalHitY = hitY,
            ScreenHitX = rootX,
            ScreenHitY = rootY,
            X11Input = new GubbTestX11Input("unconfirmed", x11.InputSequence, 8, ToEvent(motion), [])
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Wheel(horizontal: false, amount,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingX11InputReceipt wheel = await WaitForWheelReceiptAsync(window, geometry, x11.InputSequence,
            rootX, rootY, expectedButton, null, null, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", x11.InputSequence, 8, ToEvent(motion), [ToEvent(wheel)]),
            Phase = "complete"
        });
        return amount;
    }

    protected override async Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor,
        int detents, ActionAttempt attempt, CancellationToken token)
    {
        if (detents is not (-1 or 1))
            throw new NotSupportedException("X11 UiPilot menu wheel input supports one detent per action.");

        TestingMenuActionTarget target = GetMenuTarget(expected, anchor);
        TestingObservation before = await ReadMenuActionAsync(target, null, attempt, token).ConfigureAwait(false);
        TestingMenuRowPlacement placement = GetVisibleMenuPlacement(before, expected, target);
        (TestingObservation exact, TestingX11InputReceipt motion, int rootX, int rootY) =
            await MoveToMenuPointAsync(expected, target, placement, before, attempt, token).ConfigureAwait(false);
        TestingX11Observation x11 = exact.X11!;

        Update(attempt, step => step with
        {
            Phase = "insert one X11 menu wheel event",
            LogicalHitX = exact.Window!.PointerX,
            LogicalHitY = exact.Window.PointerY,
            ScreenHitX = rootX,
            ScreenHitY = rootY
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Wheel(horizontal: false, detents,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        uint expectedButton = detents < 0 ? 5u : 4u;
        TestingX11InputReceipt wheel = await WaitForWheelReceiptAsync(exact.Window!, x11.Geometry!, x11.InputSequence,
            rootX, rootY, expectedButton, expected, target, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", x11.InputSequence, 8,
                ToEvent(motion), [ToEvent(wheel)]),
            Phase = "complete"
        });
    }

    protected override async Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId,
        string? exactLabel, GubbTestMenuRow? requestedRow, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation initial = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
        TestingMenuSnapshot menu = initial.Menu ??
            throw new InvalidOperationException("There is no current registered X11 menu to activate.");
        if (menu.HeaderId != headerId || menu.HeaderRegistrationId is not { } registration ||
            menu.HeaderAttachment is not { } attachment)
            throw new InvalidOperationException("The requested header does not own the current X11 menu.");

        TestingMenuRow selected = SelectMenuRow(menu, exactLabel, requestedRow);
        if (!selected.Enabled || selected.Kind == "separator" || selected.PaneGeneration is not { } paneGeneration ||
            selected.PaneOpenerIndex is not { } paneOpener)
            throw new InvalidOperationException("The selected X11 menu row is disabled, a separator or lacks current pane identity.");

        TestingMenuActionTarget target = new(headerId, menu.SessionVersion, menu.OperationSerial,
            registration, attachment, selected.Level, selected.Index, selected.Label, selected.Kind,
            paneGeneration, paneOpener, menu.ChildGeneration, menu.ChildOpenerIndex, menu.HasOpenSubmenu,
            null, null, null);
        TestingObservation candidate = await ReadMenuActionAsync(target, null, attempt, token).ConfigureAwait(false);
        TestingMenuRowPlacement placement = GetVisibleMenuPlacement(candidate, menu, target);
        (TestingObservation exact, TestingX11InputReceipt motion, int rootX, int rootY) =
            await MoveToMenuPointAsync(menu, target, placement, candidate, attempt, token).ConfigureAwait(false);
        TestingX11Observation x11 = exact.X11!;

        Update(attempt, step => step with
        {
            Phase = "insert X11 menu row click",
            LogicalHitX = exact.Window!.PointerX,
            LogicalHitY = exact.Window.PointerY,
            ScreenHitX = rootX,
            ScreenHitY = rootY
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingX11InputReceipt[] click = await WaitForMenuClickAsync(x11.Geometry!, x11.InputSequence,
            rootX, rootY, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", x11.InputSequence, 0x110,
                ToEvent(motion), click.Select(ToEvent).ToArray())
        });
        return await WaitForMenuActionOutcomeAsync(menu, target, attempt, token).ConfigureAwait(false);
    }

    private async Task<(TestingObservation Observation, TestingX11InputReceipt Motion, int RootX, int RootY)>
        MoveToMenuPointAsync(TestingMenuSnapshot expected, TestingMenuActionTarget target,
            TestingMenuRowPlacement placement, TestingObservation before, ActionAttempt attempt, CancellationToken token)
    {
        if (before is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true } window,
                X11: { KeyboardFocused: true, Geometry: { } geometry, PointerRootX: { } pointerX,
                    PointerRootY: { } pointerY } x11 })
            throw new InvalidOperationException("The authenticated X11 menu window is not available for pointer input.");

        (int rootX, int rootY) = GetRootHitPoint(window, geometry, placement.HitX!.Value, placement.HitY!.Value);
        long afterSequence = x11.InputSequence;
        if (pointerX == rootX && pointerY == rootY)
        {
            (int awayX, int awayY) = ChooseAwayPoint(rootX, rootY, geometry.DisplayWidth, geometry.DisplayHeight);
            (int inputAwayX, int inputAwayY) = ToInputCoordinates(awayX, awayY, geometry.DisplayWidth, geometry.DisplayHeight);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.Move(inputAwayX, inputAwayY);
            }
            TestingX11InputReceipt awayMotion = await WaitForMenuPointerPositionAsync(expected, target,
                geometry, awayX, awayY, null, afterSequence, attempt, token).ConfigureAwait(false);
            afterSequence = awayMotion.Sequence;
        }

        (int inputX, int inputY) = ToInputCoordinates(rootX, rootY, geometry.DisplayWidth, geometry.DisplayHeight);
        Update(attempt, step => step with
        {
            Phase = "move X11 pointer to the current menu row",
            LogicalHitX = placement.HitX,
            LogicalHitY = placement.HitY,
            ScreenHitX = rootX,
            ScreenHitY = rootY
        });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Move(inputX, inputY);
        }

        TestingX11InputReceipt motion = await WaitForMenuPointerPositionAsync(expected, target, geometry,
            rootX, rootY, placement, afterSequence, attempt, token).ConfigureAwait(false);
        double actualX = rootX - geometry.WindowRootX - window.ContentX;
        double actualY = rootY - geometry.WindowRootY - window.ContentY;
        TestingMenuActionTarget exactTarget = target with
        {
            ExpectedPlacement = placement,
            X = actualX,
            Y = actualY
        };
        TestingObservation exact = await ReadMenuActionAsync(exactTarget, motion.Sequence, attempt, token).ConfigureAwait(false);
        if (exact is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true } exactWindow,
                X11: { KeyboardFocused: true, Geometry: { } exactGeometry, PointerRootX: { } exactRootX,
                    PointerRootY: { } exactRootY } } ||
            exactWindow.Id != window.Id || exactWindow.Handle != window.Handle || exactGeometry != geometry ||
            exactRootX != rootX || exactRootY != rootY ||
            !IsAdmittedMenuAction(exact, expected, target))
            throw new InvalidOperationException("The exact X11 pointer pixel no longer hits the selected menu row.");

        return (exact, motion, rootX, rootY);
    }

    private async Task<TestingX11InputReceipt> WaitForMenuPointerPositionAsync(TestingMenuSnapshot expected,
        TestingMenuActionTarget target, TestingX11Geometry geometry, int rootX, int rootY,
        TestingMenuRowPlacement? placement, long afterSequence, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ReadMenuActionAsync(target, afterSequence, attempt, token).ConfigureAwait(false);
            if (observation is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true } window,
                    X11: { WindowId: var actualWindowId, KeyboardFocused: true, Geometry: { } currentGeometry, PointerRootX: { } currentX,
                        PointerRootY: { } currentY, Input: { Status: "ok" } batch } } ||
                window.Id != windowId || window.Handle != 0 || actualWindowId != nativeWindowId || currentGeometry != geometry)
                throw new InvalidOperationException("The authenticated X11 window or geometry changed while moving to the menu row.");
            if (currentX != rootX || currentY != rootY)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            TestingX11InputReceipt? motion = batch.Receipts
                .Where(receipt => receipt.Sequence > afterSequence && receipt.Kind == "pointer-motion" && receipt.WindowId == nativeWindowId &&
                    MatchesPointerPixel(receipt, geometry, rootX, rootY))
                .Select(receipt => (TestingX11InputReceipt?)receipt)
                .LastOrDefault();
            if (motion is null)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (placement is not null &&
                (!IsMenuCandidate(observation, expected, target) ||
                 observation.Menu?.ActionAdmission?.Placement != placement))
                throw new InvalidOperationException("The menu pane or row changed before the X11 pointer reached it.");
            return motion.Value;
        }
    }

    private async Task<TestingX11InputReceipt> WaitForWheelReceiptAsync(TestingWindow expectedWindow,
        TestingX11Geometry expectedGeometry, long afterSequence, int targetRootX, int targetRootY,
        uint expectedButton, TestingMenuSnapshot? expectedMenu, TestingMenuActionTarget? menuTarget,
        ActionAttempt attempt, CancellationToken token)
    {
        long cursor = afterSequence;
        while (true)
        {
            TestingObservation observation = await ReadMenuV2Async(attempt, token, cursor).ConfigureAwait(false);
            if (observation is not { Window: { Host: "X11", KeyboardFocused: true } window,
                    X11: { WindowId: var actualWindowId, Geometry: { } geometry, PointerRootX: { } rootX, PointerRootY: { } rootY,
                        Input: { Status: "ok" } batch } } ||
                window.Id != expectedWindow.Id || window.Handle != expectedWindow.Handle ||
                actualWindowId != nativeWindowId || geometry != expectedGeometry ||
                rootX != targetRootX || rootY != targetRootY)
                throw new InvalidOperationException("The authenticated X11 pointer or window changed during wheel input.");

            foreach (TestingX11InputReceipt receipt in batch.Receipts)
            {
                if (receipt.Kind != "pointer-wheel" || receipt.WindowId != nativeWindowId ||
                    receipt.NativeCode is not (4 or 5) || receipt.RootX != targetRootX || receipt.RootY != targetRootY)
                    throw new InvalidOperationException("X11 did not report the requested wheel event at the admitted point.");
                if (receipt.NativeCode != expectedButton || receipt.Down != true)
                    throw new InvalidOperationException("X11 reported the opposite wheel direction.");
                cursor = receipt.Sequence;
                TestingObservation after = await ReadMenuV2Async(attempt, token, cursor).ConfigureAwait(false);
                if (expectedMenu is null)
                {
                    if (after.Menu is not null)
                        throw new InvalidOperationException("An overlay opened while ordinary content received wheel input.");
                }
                else if (menuTarget is null || after.Menu is not { } menu ||
                    !SameMenuIdentity(menu, expectedMenu) || !SameMenuPane(menu, expectedMenu) ||
                    !HasMenuAnchor(menu, menuTarget))
                    throw new InvalidOperationException("The registered menu or pane changed during wheel input.");
                return receipt;
            }

            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"X11 menu wheel confirmation returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingX11InputReceipt[]> WaitForMenuClickAsync(TestingX11Geometry expectedGeometry,
        long afterSequence,
        int rootX, int rootY, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ReadMenuV2Async(attempt, token, afterSequence).ConfigureAwait(false);
            if (observation is not { Status: "ok", Window: { Host: "X11", KeyboardFocused: true } window,
                    X11: { WindowId: var actualWindowId, Geometry: { } geometry, Input: { Status: "ok" } batch } } ||
                window.Id != windowId || actualWindowId != nativeWindowId || geometry != expectedGeometry)
                throw new InvalidOperationException("The authenticated X11 window changed during menu row activation.");
            TestingX11InputReceipt[] clicks = batch.Receipts.Where(receipt =>
                receipt.Kind == "pointer-button" && receipt.WindowId == nativeWindowId && receipt.InputCode == 0x110 &&
                MatchesPointerPixel(receipt, geometry, rootX, rootY)).ToArray();
            if (clicks.Length >= 2)
            {
                TestingX11InputReceipt[] pair = clicks.TakeLast(2).ToArray();
                if (pair[0].Down != true || pair[1].Down != false || pair[0].Sequence >= pair[1].Sequence)
                    throw new InvalidOperationException("X11 did not report an ordered left-button click on the admitted menu row.");
                return pair;
            }
            if (clicks.Length == 1 && clicks[0].Down == true)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (clicks.Length != 0)
                throw new InvalidOperationException("X11 reported only part of the menu row click.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<GubbTestMenuActionOutcome> WaitForMenuActionOutcomeAsync(TestingMenuSnapshot expected,
        TestingMenuActionTarget target, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
            if (observation.Menu is not { } current) return GubbTestMenuActionOutcome.PopupRetired;
            if (!SameMenuIdentity(current, expected)) return GubbTestMenuActionOutcome.PopupReplaced;
            if (current.HasOpenSubmenu && current.ChildOpenerIndex == target.Index &&
                current.ChildGeneration > expected.ChildGeneration)
                return GubbTestMenuActionOutcome.SubmenuOpened;
            if (!SameMenuPane(current, expected)) return GubbTestMenuActionOutcome.PopupReplaced;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ReadMenuV2Async(ActionAttempt attempt, CancellationToken token,
        long? afterSequence = null, TestingMenuActionTarget? target = null)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                MenuProtocol = TestingProtocol.MenuV2,
                MenuActionTarget = target,
                X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName,
                AfterInputSequence = afterSequence
            }, attempt, token, allowUnsupported: true, allowBlocked: true, recordText: false).ConfigureAwait(false);
            if (observation.MenuProtocol != TestingProtocol.MenuV2)
                throw new NotSupportedException("The X11 menu route requires current menu pane identity protocol support.");
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation.Status != "ok" || observation.Window is null)
                throw new InvalidOperationException($"X11 menu observation returned '{observation.Status}'. {observation.Detail}");
            return observation;
        }
    }

    private Task<TestingObservation> ReadMenuActionAsync(TestingMenuActionTarget target, long? afterSequence,
        ActionAttempt attempt, CancellationToken token) => ReadMenuV2Async(attempt, token, afterSequence, target);

    private static TestingMenuRow SelectMenuRow(TestingMenuSnapshot menu, string? exactLabel,
        GubbTestMenuRow? requested)
    {
        if (requested is null)
        {
            TestingMenuRow[] matches = menu.Rows.Where(row => row.Label == exactLabel).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException(matches.Length == 0
                    ? "No visible X11 menu row has the exact requested label."
                    : "The exact X11 menu label occurs more than once.");
            return matches[0];
        }

        TestingMenuRow selected = menu.Rows.FirstOrDefault(row => row.Level == requested.Level && row.Index == requested.Index)
            ?? throw new InvalidOperationException("The supplied row is not in the current X11 menu snapshot.");
        if (selected.Label != requested.Label || selected.Kind != requested.Kind || selected.Enabled != requested.Enabled ||
            requested.ActionTarget is not { } supplied || !SameMenuActionTarget(supplied, menu, selected))
            throw new InvalidOperationException("The supplied row does not belong to the current X11 menu snapshot.");
        return selected;
    }

    private static TestingMenuActionTarget GetMenuTarget(TestingMenuSnapshot expected, GubbTestMenuRow anchor)
    {
        TestingMenuActionTarget target = anchor.ActionTarget ??
            throw new InvalidOperationException("The X11 menu row has no current registered identity.");
        TestingMenuRow? row = expected.Rows.FirstOrDefault(item => item.Level == anchor.Level && item.Index == anchor.Index);
        if (row is null || !SameMenuActionTarget(target, expected, row))
            throw new InvalidOperationException("The X11 menu row does not belong to the supplied menu snapshot.");
        return target;
    }

    private static bool SameMenuActionTarget(TestingMenuActionTarget target, TestingMenuSnapshot menu, TestingMenuRow row) =>
        target.HeaderId == menu.HeaderId && target.SessionVersion == menu.SessionVersion &&
        target.OperationSerial == menu.OperationSerial && target.RegistrationId == menu.HeaderRegistrationId &&
        target.Attachment == menu.HeaderAttachment && target.Level == row.Level && target.Index == row.Index &&
        target.Label == row.Label && target.Kind == row.Kind && target.PaneGeneration == row.PaneGeneration &&
        target.PaneOpenerIndex == row.PaneOpenerIndex && target.ChildGeneration == menu.ChildGeneration &&
        target.ChildOpenerIndex == menu.ChildOpenerIndex && target.HasOpenSubmenu == menu.HasOpenSubmenu;

    private static TestingMenuRowPlacement GetVisibleMenuPlacement(TestingObservation observation,
        TestingMenuSnapshot expected, TestingMenuActionTarget target)
    {
        if (!IsMenuCandidate(observation, expected, target) ||
            observation.Menu?.ActionAdmission?.Placement is not { FullyVisible: true } placement ||
            placement.HitX is not { } hitX || placement.HitY is not { } hitY ||
            !double.IsFinite(hitX) || !double.IsFinite(hitY) || !double.IsFinite(placement.ClipLeft) ||
            !double.IsFinite(placement.ClipTop) || !double.IsFinite(placement.ClipWidth) || placement.ClipWidth <= 0 ||
            !double.IsFinite(placement.ClipHeight) || placement.ClipHeight <= 0)
            throw new InvalidOperationException(observation.Menu?.ActionAdmission?.Detail ??
                "The X11 menu row has no fully visible hit inside its current popup clip.");
        return placement;
    }

    private static bool IsMenuCandidate(TestingObservation observation, TestingMenuSnapshot expected,
        TestingMenuActionTarget target) => observation is
        { Status: "ok", Window: { Host: "X11", KeyboardFocused: true },
            Menu.ActionAdmission: { CandidateReady: true, Placement: { FullyVisible: true } } } &&
        observation.Menu is { } menu && SameMenuIdentity(menu, expected) && SameMenuPane(menu, expected) &&
        HasMenuAnchor(menu, target);

    private static bool IsAdmittedMenuAction(TestingObservation observation, TestingMenuSnapshot expected,
        TestingMenuActionTarget target) => observation is
        { Status: "ok", Window: { Host: "X11", KeyboardFocused: true },
            Menu.ActionAdmission.Admitted: true } && observation.Menu is { } menu &&
        SameMenuIdentity(menu, expected) && SameMenuPane(menu, expected) && HasMenuAnchor(menu, target);

    private static bool SameMenuIdentity(TestingMenuSnapshot first, TestingMenuSnapshot second) =>
        first.HeaderId == second.HeaderId && first.SessionVersion == second.SessionVersion &&
        first.OperationSerial == second.OperationSerial && first.HeaderRegistrationId == second.HeaderRegistrationId &&
        first.HeaderAttachment == second.HeaderAttachment;

    private static bool SameMenuPane(TestingMenuSnapshot first, TestingMenuSnapshot second) =>
        first.HasOpenSubmenu == second.HasOpenSubmenu && first.ChildGeneration == second.ChildGeneration &&
        first.ChildOpenerIndex == second.ChildOpenerIndex;

    private static bool HasMenuAnchor(TestingMenuSnapshot menu, TestingMenuActionTarget target) =>
        menu.Rows.Any(row => row.Level == target.Level && row.Index == target.Index && row.Label == target.Label &&
            row.Kind == target.Kind && row.PaneGeneration == target.PaneGeneration &&
            row.PaneOpenerIndex == target.PaneOpenerIndex);
}
