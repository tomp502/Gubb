using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    private async Task ClickMenuHeaderAsync(string id, long registration, long attachment,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation candidate = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (candidate is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false } window,
                Wayland: { KeyboardEntered: true } wayland,
                Element: { MenuBarHeader: true, Enabled: true, Visible: true, HitX: { } hitX, HitY: { } hitY } element } ||
            element.MenuBarRegistrationId != registration || element.MenuBarAttachment != attachment)
            throw new InvalidOperationException("The registered Wayland menu header has no current input admission.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation fresh = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (fresh is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false } freshWindow,
                Wayland: { KeyboardEntered: true } freshWayland,
                Element: { MenuBarHeader: true, Enabled: true, Visible: true, HitX: { } freshHitX, HitY: { } freshHitY } freshElement } ||
            !SamePopupWindow(window, freshWindow) || wayland.Geometry != freshWayland.Geometry ||
            !SameMenuHeader(element, freshElement, registration, attachment))
            throw new InvalidOperationException("The registered menu header changed during pointer calibration.");

        (int inputX, int inputY) = map.ToInput(freshHitX, freshHitY, freshWayland.Geometry);
        freshWayland = await MoveAwayIfAlreadyAtAsync(inputX, inputY, freshWayland, attempt, token)
            .ConfigureAwait(false);
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(inputX, inputY,
            freshWayland, freshWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow,
                Wayland: { PointerEntered: true } movedWayland } || !SamePopupWindow(freshWindow, movedWindow) ||
            movedWindow.KeyboardFocused != true || movedWindow.InputBlocked ||
            movedWindow.PointerX is not { } actualX || movedWindow.PointerY is not { } actualY ||
            Math.Abs(actualX - freshHitX) > 1 || Math.Abs(actualY - freshHitY) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the registered menu header.");

        TestingObservation menu = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
        if (menu.Menu is not null || menu.Window is not { } menuWindow || !SamePopupWindow(movedWindow, menuWindow))
            throw new InvalidOperationException("A menu opened or the owning window changed before the header click.");
        TestingObservation exact = await ObserveAsync(new TestingRequest(id, actualX, actualY)
        { AfterInputSequence = movedWayland.InputSequence }, attempt, token, recordText: false).ConfigureAwait(false);
        if (ReadBatch(exact, movedWayland.InputSequence).Length != 0 ||
            exact is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true,
                    InputBlocked: false } exactWindow,
                Wayland: { PointerEntered: true } exactWayland,
                Element: { MenuBarHeader: true, Enabled: true, Visible: true, HitX: { } exactHitX, HitY: { } exactHitY } exactElement } ||
            !SamePopupWindow(movedWindow, exactWindow) || exactWindow.PointerX != actualX || exactWindow.PointerY != actualY ||
            exactWayland.Geometry != movedWayland.Geometry || exactHitX != actualX || exactHitY != actualY ||
            !SameMenuHeader(element, exactElement, registration, attachment))
            throw new InvalidOperationException("The exact Wayland menu header changed before native click insertion.");

        var evidence = new GubbTestWaylandInput("unconfirmed", exactWayland.InputSequence, 0x110,
            ToEvent(motion), []);
        Update(attempt, step => step with { Phase = "local Linux menu header click", LogicalHitX = actualX, LogicalHitY = actualY });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(exactWayland);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = (inputX, inputY);
            Update(attempt, step => step with { WaylandInput = evidence });
        }
        await ConfirmTypedButtonPairAsync(exactWayland, motion, evidence, attempt, token).ConfigureAwait(false);
    }

    protected override async Task PressComboBoxPopupKeyCoreAsync(string id, long ownerIdentity,
        long ownerAttachment, long popupGeneration, GubbTestKey key, GubbTestDataGridCellLocator? gridCell,
        ActionAttempt attempt, CancellationToken token)
    {
        var target = new TestingComboBoxPopupKeyTarget(ownerIdentity, ownerAttachment, popupGeneration, key.ToString());
        TestingRequest request = new(id)
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupKeyTarget = target,
            DataGridProtocol = gridCell is null ? null : TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = gridCell is null ? null : new TestingDataGridActionTarget(gridCell.GridIdentity,
                gridCell.GridAttachment, gridCell.RowGeneration, gridCell.RowIdentity, gridCell.Column, gridCell.Header),
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        bool IsCurrent(TestingObservation observation) => observation is
            { Status: "ok", ComboBoxPopupProtocol: TestingProtocol.ComboBoxPopupV1,
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
                ComboBoxPopup: { OwnerIdentity: var actualOwner, OwnerAttachment: var actualAttachment,
                    PopupGeneration: var actualGeneration, Action.Admitted: true } } &&
            actualOwner == ownerIdentity && actualAttachment == ownerAttachment && actualGeneration == popupGeneration &&
            (gridCell is null || IsCurrentDataGridChoicePopup(observation, gridCell, requireKeyAdmission: true));

        await SendTypedKeyAsync(key, request, IsCurrent, allowBlockedAfterInput: true,
            verifyAfter: key == GubbTestKey.Escape ? null : IsCurrent, attempt, token).ConfigureAwait(false);
    }

    protected override async Task OpenDataGridChoicePopupCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingRequest request = new(id)
        {
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = new TestingDataGridActionTarget(cell.GridIdentity, cell.GridAttachment,
                cell.RowGeneration, cell.RowIdentity, cell.Column, cell.Header),
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        bool IsCurrent(TestingObservation observation) => observation is
            { Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false } } &&
            IsCurrentDataGridChoiceEditor(observation, cell);

        await SendTypedKeyAsync(GubbTestKey.Space, request, IsCurrent, allowBlockedAfterInput: true,
            verifyAfter: null, attempt, token).ConfigureAwait(false);

        TestingRequest popupRequest = request with { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1 };
        TestingObservation opened;
        while (true)
        {
            opened = await ObserveAsync(popupRequest, attempt, token,
                allowUnsupported: true, allowBlocked: true, recordText: false).ConfigureAwait(false);
            if (opened.Status != "not-ready") break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        if (!IsCurrentDataGridChoicePopup(opened, cell, requireKeyAdmission: false))
            throw new InvalidOperationException($"Space did not open a current popup for the selected DataGrid choice editor: {opened.Status}. {opened.Detail}");
    }

    protected override async Task PressCalendarDatePopupKeyCoreAsync(GubbTestCalendarDateLocator locator,
        GubbTestKey key, ActionAttempt attempt, CancellationToken token)
    {
        if (locator.PopupGeneration is not { } popupGeneration)
            throw new NotSupportedException("Local Linux key input is available for an open DatePicker popup, not a Calendar grid.");
        var target = new TestingCalendarDateKeyTarget(locator.Target, key.ToString());
        TestingRequest request = new(locator.CalendarId)
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
            CalendarDateTarget = locator.Target,
            CalendarDateKeyTarget = target,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        bool IsCurrent(TestingObservation observation) => observation is
            { Status: "ok", CalendarDateProtocol: TestingProtocol.CalendarDateProtocolName,
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
                CalendarDate: { OwnerIdentity: var ownerIdentity, OwnerAttachment: var attachment,
                    PopupGeneration: var currentGeneration }, CalendarDateAdmission: { Admitted: true } } &&
            ownerIdentity == locator.OwnerIdentity && attachment == locator.OwnerAttachment &&
            currentGeneration == popupGeneration;

        await SendTypedKeyAsync(key, request, IsCurrent, allowBlockedAfterInput: true,
            verifyAfter: null, attempt, token).ConfigureAwait(false);
        if (key != GubbTestKey.Down) return;

        TestingObservation after;
        while (true)
        {
            after = await ObserveAsync(new TestingRequest(locator.CalendarId)
            {
                CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
            }, attempt, token, allowUnsupported: true, allowBlocked: true, recordText: false).ConfigureAwait(false);
            if (after.Status != "not-ready") break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        if (after is not { Status: "ok", CalendarDateProtocol: TestingProtocol.CalendarDateProtocolName,
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true } window,
                Wayland: { KeyboardEntered: true }, CalendarDate: { } current } ||
            window.Id != locator.WindowId || current.WindowId != locator.WindowId ||
            current.OwnerIdentity != locator.OwnerIdentity || current.OwnerAttachment != locator.OwnerAttachment ||
            current.PopupGeneration != popupGeneration || !current.Enabled || !current.Visible)
            throw new InvalidOperationException("DatePicker Down changed or retired the exact live popup owner.");
    }

    protected override async Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null) throw new NotSupportedException("Local Linux menu Escape does not support scoped dialogs.");
        TestingRequest request = new()
        {
            MenuProtocol = TestingProtocol.MenuV2,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        bool IsCurrent(TestingObservation observation) => observation is
            { Status: "ok", MenuProtocol: TestingProtocol.MenuV2,
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
                Menu.EscapeAdmission: true, Menu: { } menu } && SameMenuIdentity(menu, expected) &&
            SameMenuPane(menu, expected) && !menu.HasOpenSubmenu;

        await SendTypedKeyAsync(GubbTestKey.Escape, request, IsCurrent, allowBlockedAfterInput: true,
            verifyAfter: null, attempt, token).ConfigureAwait(false);
    }

    protected override async Task OpenMenuByKeyboardCoreAsync(string headerId, long registrationId, long attachment,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingRequest request = new()
        {
            Id = headerId,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        string? ownerWindowId = null;
        uint? ownerSurfaceId = null;
        bool IsCurrent(TestingObservation observation, bool requireModeAdmission)
        {
            TestingWindow window = RequireRegisteredMenuBarHeader(observation, headerId, registrationId,
                attachment, requireModeAdmission);

            if (ownerWindowId is null)
            {
                ownerWindowId = window.Id;
                ownerSurfaceId = observation.Wayland?.SurfaceId;
            }
            return window.Id == ownerWindowId && observation.Wayland?.SurfaceId == ownerSurfaceId;
        }

        await SendTypedKeyAsync(GubbTestKey.F10, request,
            observation => IsCurrent(observation, requireModeAdmission: false),
            allowBlockedAfterInput: true, verifyAfter: null, attempt, token).ConfigureAwait(false);
        await SendTypedKeyAsync(GubbTestKey.Down, request,
            observation => IsCurrent(observation, requireModeAdmission: true),
            allowBlockedAfterInput: true, verifyAfter: null, attempt, token).ConfigureAwait(false);
    }

    protected override async Task PressMenuKeyCoreAsync(TestingMenuSnapshot expected, GubbTestKey key,
        string exactRowLabel, ActionAttempt attempt, CancellationToken token)
    {
        TestingRequest request = new()
        {
            MenuProtocol = TestingProtocol.MenuV2,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        string? ownerWindowId = null;
        uint? ownerSurfaceId = null;

        bool IsCurrent(TestingObservation observation)
        {
            if (observation is not
                { Status: "ok", MenuProtocol: TestingProtocol.MenuV2,
                    Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
                    Wayland: { KeyboardEntered: true, Keyboard: { Shift: false, Control: false, Alt: false,
                        Super: false, LevelThree: false } } } ||
                !HasHeaderlessMenuAction(observation.Menu, expected, exactRowLabel, requireSelected: key == GubbTestKey.Enter))
                return false;

            string currentWindowId = observation.Window!.Id;
            uint currentSurfaceId = observation.Wayland!.SurfaceId;
            if (ownerWindowId is null)
            {
                ownerWindowId = currentWindowId;
                ownerSurfaceId = currentSurfaceId;
            }
            if (currentWindowId != ownerWindowId || currentSurfaceId != ownerSurfaceId) return false;
            return true;
        }

        await SendTypedKeyAsync(key, request, IsCurrent, allowBlockedAfterInput: true,
            verifyAfter: null, attempt, token).ConfigureAwait(false);

        if (key == GubbTestKey.Down)
        {
            TestingObservation selected = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
            if (!HasHeaderlessMenuAction(selected.Menu, expected, exactRowLabel, requireSelected: true) ||
                selected.Window?.Id != ownerWindowId || selected.Wayland?.SurfaceId != ownerSurfaceId)
                throw new InvalidOperationException("Wayland Down did not select the intended row in the same headerless menu.");
            return;
        }

        while (true)
        {
            TestingObservation after = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
            if (after.Menu is { } current && !SameMenuIdentity(current, expected))
                throw new InvalidOperationException("A different menu replaced the selected headerless menu action.");
            if (after.Menu is null && after.Window is { Host: "Wayland", Handle: 0,
                    InputBlocked: false, KeyboardFocused: true } window &&
                window.Id == ownerWindowId && after.Wayland is { SurfaceId: var surfaceId, KeyboardEntered: true } &&
                surfaceId == ownerSurfaceId)
                return;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task SendTypedKeyAsync(GubbTestKey key, TestingRequest request,
        Func<TestingObservation, bool> isCurrent, bool allowBlockedAfterInput,
        Func<TestingObservation, bool>? verifyAfter, ActionAttempt attempt, CancellationToken token)
    {
        async Task<TestingObservation> ReadCurrent()
        {
            while (true)
            {
                TestingObservation observation = await ObserveAsync(request, attempt, token,
                    allowUnsupported: true, allowBlocked: true, allowClosed: true, recordText: false).ConfigureAwait(false);
                if (observation.Status == "ok" && observation.Wayland?.Keyboard is null)
                    throw new NotSupportedException("The authenticated Wayland host does not expose its active keymap.");
                if (observation is { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
                        Wayland: { KeyboardEntered: true, Keyboard: { } keyboard } })
                {
                    if (keyboard.Shift || keyboard.Control || keyboard.Alt || keyboard.Super || keyboard.LevelThree)
                        throw new InvalidOperationException("The Wayland keyboard has a held modifier; no key was sent.");
                    if (!isCurrent(observation))
                        throw new InvalidOperationException("The exact popup or menu key admission is no longer current.");
                    return observation;
                }
                if (observation.Status is not ("ok" or "not-ready"))
                    throw new InvalidOperationException($"Typed Wayland key admission returned '{observation.Status}'. {observation.Detail}");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }
        }

        _ = await ReadCurrent().ConfigureAwait(false);
        TestingObservation before = await ReadCurrent().ConfigureAwait(false);
        TestingWaylandObservation wayland = before.Wayland!;
        bool blockedAtAdmission = before.Window?.InputBlocked == true;
        uint code = ResolveKey(key, wayland.Keyboard!);
        var expectedEvents = new (uint Code, bool Down)[] { (code, true), (code, false) };
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, code, null, []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            input.Press(code, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { Phase = "local Linux typed popup key", WaylandInput = evidence });
        }
        await ConfirmInputAsync(wayland, null, null, evidence, "keyboard-key", attempt, token,
            expectedEvents, allowBlockedAfterInput: allowBlockedAfterInput,
            allowBlockedAtAdmission: allowBlockedAfterInput && blockedAtAdmission).ConfigureAwait(false);
        if (verifyAfter is not null)
        {
            TestingObservation after = await ReadCurrent().ConfigureAwait(false);
            if (!verifyAfter(after))
                throw new InvalidOperationException("The current popup or menu owner changed after the typed key was delivered.");
        }
    }

    protected override async Task ClickComboBoxDisclosureCoreAsync(string id, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingObservation initial = await ObserveComboBoxDisclosureAsync(id, null, null, null, attempt, token)
            .ConfigureAwait(false);
        if (initial.ComboBoxDisclosure is null || initial.Status != "ok")
            throw new InvalidOperationException($"The ComboBox disclosure has no authenticated Wayland admission. {initial.Detail}");
        TestingComboBoxDisclosureState initialDisclosure = initial.ComboBoxDisclosure;

        Task<TestingObservation> ObserveDisclosure(double? x, double? y, long? _)
        {
            TestingComboBoxDisclosureTarget? target = x is double actualX && y is double actualY
                ? ToDisclosureTarget(initialDisclosure, actualX, actualY)
                : null;
            return ObserveComboBoxDisclosureAsync(id, x, y, target, attempt, token);
        }

        await ClickTypedPointAsync(attempt, token,
            ObserveDisclosure,
            observation => observation.ComboBoxDisclosure is { } state ? (state.HitX, state.HitY) : null,
            observation => observation is { Status: "ok", Window: { Host: "Wayland", Handle: 0,
                    KeyboardFocused: true, InputBlocked: false }, ComboBoxDisclosureProtocol: TestingProtocol.ComboBoxPopupV1,
                ComboBoxDisclosure: not null },
            observation => observation.ComboBoxDisclosure?.Action?.Admitted == true,
            SameComboDisclosure).ConfigureAwait(false);
    }

    protected override async Task<GubbTestComboBoxPopupActionResult> ClickComboBoxPopupRowCoreAsync(
        GubbTestComboBoxPopupRow row, ActionAttempt attempt, CancellationToken token)
    {
        TestingComboBoxPopupActionTarget target = ToPopupTarget(row, row.X, row.Y);
        TestingObservation initial = await ObserveComboBoxPopupAsync(row.Id, target, null, attempt, token).ConfigureAwait(false);
        if (initial is not { Status: "ok", ComboBoxPopup.Action: { Admitted: true } })
            return RefusedPopupAction(initial, row.PopupGeneration);

        await ClickTypedPointAsync(attempt, token,
            (x, y, _) => ObserveComboBoxPopupAsync(row.Id, target with { X = x ?? row.X, Y = y ?? row.Y }, null, attempt, token),
            observation => observation.ComboBoxPopup?.Action?.Row is { } admitted
                ? (admitted.HitX, admitted.HitY) : null,
            observation => observation is { Status: "ok", Window: { Host: "Wayland", Handle: 0,
                    KeyboardFocused: true } } && observation.ComboBoxPopup?.Action?.Admitted == true,
            observation => observation is { Status: "ok", Window: { Host: "Wayland", Handle: 0,
                    KeyboardFocused: true } } && observation.ComboBoxPopup?.Action?.Admitted == true,
            SameComboPopupAction, allowInputBlocked: true).ConfigureAwait(false);
        return new(true, "clicked", row.PopupGeneration);
    }

    protected override async Task ClickCalendarDateCoreAsync(GubbTestCalendarDateLocator locator,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation initial = await ObserveCalendarDateAsync(locator, null, null, attempt, token).ConfigureAwait(false);
        if (initial.CalendarDateAdmission is not { Admitted: true, Geometry: { } geometry })
            throw new InvalidOperationException($"The exact Calendar date has no current Wayland admission. {initial.CalendarDateAdmission?.Refusal ?? initial.Detail}");
        if (VisibleCalendarHit(geometry) is null)
            throw new InvalidOperationException("The exact Calendar date has no visible hit area.");

        await ClickTypedPointAsync(attempt, token,
            (actualX, actualY, _) => ObserveCalendarDateAsync(locator, actualX, actualY, attempt, token),
            observation => observation.CalendarDateAdmission?.Geometry is { } currentGeometry
                ? VisibleCalendarHit(currentGeometry) : null,
            observation => IsCalendarPointerAdmission(observation, locator.PopupGeneration is not null, hitRequired: false),
            observation => IsCalendarPointerAdmission(observation, locator.PopupGeneration is not null, hitRequired: true),
            (first, second) => first.CalendarDate == second.CalendarDate &&
                first.CalendarDateAdmission?.Geometry == second.CalendarDateAdmission?.Geometry,
            allowInputBlocked: locator.PopupGeneration is not null).ConfigureAwait(false);
    }

    protected override Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId,
        string? exactLabel, GubbTestMenuRow? requestedRow, ActionAttempt attempt, CancellationToken token) =>
        ActivateMenuRowCoreAsync(headerId, exactLabel, requestedRow, attempt, token, waitForOutcome: true);

    private async Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId,
        string? exactLabel, GubbTestMenuRow? requestedRow, ActionAttempt attempt, CancellationToken token,
        bool waitForOutcome)
    {
        TestingObservation initial = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
        TestingMenuSnapshot menu = initial.Menu ??
            throw new InvalidOperationException("There is no current registered menu to activate.");
        if (menu.HeaderId != headerId || menu.HeaderRegistrationId is not { } registration ||
            menu.HeaderAttachment is not { } attachment)
            throw new InvalidOperationException("The requested header does not own the current registered menu.");

        TestingMenuRow selected;
        if (requestedRow is null)
        {
            TestingMenuRow[] matches = menu.Rows.Where(row => string.Equals(row.Label, exactLabel, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException(matches.Length == 0
                    ? "No visible menu row has the exact requested label."
                    : "The exact menu label occurs more than once.");
            selected = matches[0];
        }
        else
        {
            selected = menu.Rows.FirstOrDefault(row => row.Level == requestedRow.Level && row.Index == requestedRow.Index)
                ?? throw new InvalidOperationException("The supplied row is not in the current menu snapshot.");
            if (!SamePublicMenuRow(selected, requestedRow, menu))
                throw new InvalidOperationException("The supplied row does not belong to the current menu snapshot.");
        }
        if (!selected.Enabled || selected.Kind == "separator" || selected.PaneGeneration is not { } paneGeneration ||
            selected.PaneOpenerIndex is not { } paneOpener)
            throw new InvalidOperationException("The selected menu row is disabled, a separator or lacks current pane identity.");

        var target = new TestingMenuActionTarget(headerId, menu.SessionVersion, menu.OperationSerial,
            registration, attachment, selected.Level, selected.Index, selected.Label, selected.Kind,
            paneGeneration, paneOpener, menu.ChildGeneration, menu.ChildOpenerIndex, menu.HasOpenSubmenu,
            null, null, null);
        TestingMenuRowPlacement? expectedPlacement = null;
        async Task<TestingObservation> ObserveAction(double? x, double? y, long? after)
        {
            TestingMenuActionTarget action = target with
            {
                ExpectedPlacement = x is null ? null : expectedPlacement,
                X = x,
                Y = y
            };
            TestingObservation observation = await ObserveMenuActionAsync(action, after, attempt, token).ConfigureAwait(false);
            if (x is null) expectedPlacement = observation.Menu?.ActionAdmission?.Placement;
            return observation;
        }
        await ClickTypedPointAsync(attempt, token,
            ObserveAction,
            observation => observation.Menu?.ActionAdmission?.Placement is { HitX: { } x, HitY: { } y } ? (x, y) : null,
            observation => IsMenuCandidate(observation, menu, target),
            observation => IsMenuActionAdmitted(observation, menu, target),
            SameMenuAction, allowInputBlocked: true, allowOwnerHandoff: !waitForOutcome).ConfigureAwait(false);
        if (!waitForOutcome) return GubbTestMenuActionOutcome.PopupRetired;
        return await WaitForMenuActionOutcomeAsync(menu, target, attempt, token).ConfigureAwait(false);
    }

    protected override async Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor,
        int detents, ActionAttempt attempt, CancellationToken token)
    {
        TestingMenuActionTarget supplied = anchor.ActionTarget ??
            throw new InvalidOperationException("The menu row has no current registered identity.");
        if (expected.HeaderId != supplied.HeaderId || expected.SessionVersion != supplied.SessionVersion ||
            expected.OperationSerial != supplied.OperationSerial || expected.HeaderRegistrationId != supplied.RegistrationId ||
            expected.HeaderAttachment != supplied.Attachment)
            throw new InvalidOperationException("The wheel anchor does not belong to the supplied menu snapshot.");
        TestingObservation initial = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
        TestingMenuSnapshot current = initial.Menu ?? throw new InvalidOperationException("There is no open menu to wheel.");
        if (!SameMenuIdentity(current, expected) || !SameMenuPane(current, expected) || !HasMenuAnchor(current, supplied))
            throw new InvalidOperationException("The registered menu or expected popup pane changed before wheel input.");
        var target = supplied with { ExpectedPlacement = null, X = null, Y = null };

        TestingObservation candidate = await ObserveMenuActionAsync(target, null, attempt, token).ConfigureAwait(false);
        if (!IsMenuCandidate(candidate, expected, target) ||
            candidate.Menu?.ActionAdmission?.Placement is not { FullyVisible: true } placement ||
            placement.HitX is not { } hitX || placement.HitY is not { } hitY ||
            !double.IsFinite(placement.ClipLeft) || !double.IsFinite(placement.ClipTop) ||
            !double.IsFinite(placement.ClipWidth) || placement.ClipWidth <= 0 ||
            !double.IsFinite(placement.ClipHeight) || placement.ClipHeight <= 0)
            throw new InvalidOperationException(candidate.Menu?.ActionAdmission?.Detail ??
                "The menu row has no fully visible hit inside its popup viewport.");
        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        candidate = await ObserveMenuActionAsync(target, null, attempt, token).ConfigureAwait(false);
        if (!IsMenuCandidate(candidate, expected, target) ||
            candidate.Menu?.ActionAdmission?.Placement is not { FullyVisible: true } freshPlacement ||
            freshPlacement != placement || candidate.Window is not { } window || candidate.Wayland is not { } wayland)
            throw new InvalidOperationException("The menu row or placement changed during pointer calibration.");

        (int inputX, int inputY) = map.ToInput(hitX, hitY, wayland.Geometry);
        wayland = await MoveAwayIfAlreadyAtAsync(inputX, inputY, wayland, attempt, token)
            .ConfigureAwait(false);
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(inputX, inputY,
            wayland, wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow,
                Wayland: { PointerEntered: true } movedWayland } || !SamePopupWindow(window, movedWindow) ||
            movedWindow.KeyboardFocused != true ||
            movedWindow.PointerX is not { } actualX ||
            movedWindow.PointerY is not { } actualY || Math.Abs(actualX - hitX) > 1 || Math.Abs(actualY - hitY) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted menu row.");

        TestingMenuActionTarget exactTarget = target with { ExpectedPlacement = placement, X = actualX, Y = actualY };
        TestingObservation exact = await ObserveMenuActionAsync(exactTarget, movedWayland.InputSequence, attempt, token).ConfigureAwait(false);
        if (ReadBatch(exact, movedWayland.InputSequence).Length != 0 || !IsMenuActionAdmitted(exact, expected, target) ||
            exact.Window is not { } exactWindow || exact.Wayland is not { PointerEntered: true } exactWayland ||
            !SamePopupWindow(movedWindow, exactWindow) || exactWindow.PointerX != actualX || exactWindow.PointerY != actualY ||
            exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The exact Wayland point no longer admits the selected menu pane.");

        var evidence = new GubbTestWaylandInput("unconfirmed", exactWayland.InputSequence, 0,
            ToEvent(motion), []);
        Update(attempt, step => step with { Phase = "local Linux menu wheel", LogicalHitX = actualX, LogicalHitY = actualY });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(exactWayland);
            input.Wheel(horizontal: false, detents,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = (inputX, inputY);
            Update(attempt, step => step with { WaylandInput = evidence });
        }
        await ConfirmMenuWheelAsync(expected, motion, detents, evidence, attempt, token).ConfigureAwait(false);
    }

    private async Task<TestingObservation> ReadMenuV2Async(ActionAttempt attempt, CancellationToken token,
        TestingMenuActionTarget? target = null, long? after = null)
    {
        while (true)
        {
            var request = new TestingRequest
            {
                MenuProtocol = TestingProtocol.MenuV2,
                MenuActionTarget = target,
                AfterInputSequence = after
            };
            TestingObservation observation = await ObserveAsync(request, attempt, token,
                allowUnsupported: true, allowBlocked: true, recordText: target is null).ConfigureAwait(false);
            if (observation.MenuProtocol != TestingProtocol.MenuV2)
                throw new NotSupportedException("The Linux menu route requires the current pane identity protocol.");
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation.Status != "ok" || observation.Window is null)
                throw new InvalidOperationException($"Menu observation returned '{observation.Status}'. {observation.Detail}");
            return observation;
        }
    }

    private async Task<TestingObservation> ObserveMenuActionAsync(TestingMenuActionTarget target, long? after,
        ActionAttempt attempt, CancellationToken token) =>
        await ReadMenuV2Async(attempt, token, target, after).ConfigureAwait(false);

    private static bool IsMenuCandidate(TestingObservation observation, TestingMenuSnapshot expected,
        TestingMenuActionTarget target) =>
        observation is { Status: "ok", MenuProtocol: TestingProtocol.MenuV2,
            Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
            Menu.ActionAdmission: { CandidateReady: true, Placement: { FullyVisible: true } } } &&
        observation.Menu is { } menu && SameMenuIdentity(menu, expected) && SameMenuPane(menu, expected) &&
        HasMenuAnchor(menu, target);

    private static bool IsMenuActionAdmitted(TestingObservation observation, TestingMenuSnapshot expected,
        TestingMenuActionTarget target) =>
        observation is { Status: "ok", MenuProtocol: TestingProtocol.MenuV2,
            Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true },
            Menu.ActionAdmission.Admitted: true } && observation.Menu is { } menu &&
        SameMenuIdentity(menu, expected) && SameMenuPane(menu, expected) && HasMenuAnchor(menu, target);

    private static bool SameMenuAction(TestingObservation first, TestingObservation second)
    {
        if (first.Menu is not { } left || second.Menu is not { } right ||
            !SameMenuIdentity(left, right) || !SameMenuPane(left, right)) return false;
        if (left.Rows.Count != right.Rows.Count) return false;
        for (int i = 0; i < left.Rows.Count; i++)
        {
            if ((left.Rows[i] with { Selected = false }) != (right.Rows[i] with { Selected = false }))
                return false;
        }
        return true;
    }

    private static bool SameMenuIdentity(TestingMenuSnapshot? first, TestingMenuSnapshot? second) =>
        first is not null && second is not null && first.HeaderId == second.HeaderId &&
        first.SessionVersion == second.SessionVersion && first.OperationSerial == second.OperationSerial &&
        first.HeaderRegistrationId == second.HeaderRegistrationId && first.HeaderAttachment == second.HeaderAttachment;

    private static bool SameMenuPane(TestingMenuSnapshot first, TestingMenuSnapshot second) =>
        first.HasOpenSubmenu == second.HasOpenSubmenu && first.ChildGeneration == second.ChildGeneration &&
        first.ChildOpenerIndex == second.ChildOpenerIndex;

    private static bool HasMenuAnchor(TestingMenuSnapshot menu, TestingMenuActionTarget target) =>
        menu.Rows.Any(row => row.Level == target.Level && row.Index == target.Index && row.Label == target.Label &&
            row.Kind == target.Kind && row.PaneGeneration == target.PaneGeneration &&
            row.PaneOpenerIndex == target.PaneOpenerIndex);

    private static bool SamePublicMenuRow(TestingMenuRow current, GubbTestMenuRow requested,
        TestingMenuSnapshot menu)
    {
        TestingMenuActionTarget? target = requested.ActionTarget;
        return target is not null && current.Level == requested.Level && current.Index == requested.Index &&
            current.Label == requested.Label && current.Kind == requested.Kind && current.Enabled == requested.Enabled &&
            target.SessionVersion == menu.SessionVersion && target.OperationSerial == menu.OperationSerial &&
            target.HeaderId == menu.HeaderId && target.RegistrationId == menu.HeaderRegistrationId &&
            target.Attachment == menu.HeaderAttachment && target.Level == current.Level && target.Index == current.Index &&
            target.Label == current.Label && target.Kind == current.Kind &&
            target.PaneGeneration == current.PaneGeneration && target.PaneOpenerIndex == current.PaneOpenerIndex &&
            target.ChildGeneration == menu.ChildGeneration && target.ChildOpenerIndex == menu.ChildOpenerIndex &&
            target.HasOpenSubmenu == menu.HasOpenSubmenu;
    }

    private async Task<GubbTestMenuActionOutcome> WaitForMenuActionOutcomeAsync(TestingMenuSnapshot expected,
        TestingMenuActionTarget target, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation after = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
            if (after.Menu is null) return GubbTestMenuActionOutcome.PopupRetired;
            TestingMenuSnapshot current = after.Menu;
            if (!SameMenuIdentity(current, expected)) return GubbTestMenuActionOutcome.PopupReplaced;
            bool childOpened = current.HasOpenSubmenu && current.ChildOpenerIndex == target.Index &&
                current.ChildGeneration > expected.ChildGeneration;
            if (childOpened) return GubbTestMenuActionOutcome.SubmenuOpened;
            if (!SameMenuPane(current, expected)) return GubbTestMenuActionOutcome.PopupReplaced;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task ConfirmMenuWheelAsync(TestingMenuSnapshot expected, TestingWaylandInputReceipt motion,
        int detents, GubbTestWaylandInput evidence, ActionAttempt attempt, CancellationToken token)
    {
        long cursor = evidence.AfterSequence;
        TestingWaylandInputReceipt? wheel = null;
        while (wheel is null)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor }, attempt, token)
                .ConfigureAwait(false);
            if (observation.Wayland?.Input is not { Status: "ok" })
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            foreach (TestingWaylandInputReceipt receipt in ReadBatch(observation, cursor))
            {
                if (receipt.Kind != "pointer-axis" || receipt.Code != 0 || receipt.Time is null ||
                    receipt.Value is not { } value || value == 0 || Math.Sign(value) != -Math.Sign(detents) ||
                    receipt.FixedX != motion.FixedX || receipt.FixedY != motion.FixedY ||
                    receipt.Serial is not null || receipt.Down is not null)
                    throw new InvalidOperationException("Wayland did not report the requested vertical menu wheel axis and direction.");
                wheel = receipt;
                cursor = receipt.Sequence;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Menu wheel confirmation returned '{observation.Status}'. {observation.Detail}");
            if (observation.Wayland?.PointerEntered == false || observation.Wayland?.KeyboardEntered == false)
                throw new InvalidOperationException("The Wayland pointer or keyboard left the authenticated surface during menu scrolling.");
            if (wheel is null) await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        TestingObservation afterMenu = await ReadMenuV2Async(attempt, token).ConfigureAwait(false);
        if (afterMenu.Menu is not { } current || !SameMenuIdentity(current, expected) || !SameMenuPane(current, expected))
            throw new InvalidOperationException("The registered menu or pane changed during wheel input.");
        Update(attempt, step => step with
        {
            WaylandInput = evidence with { Status = "confirmed", Events = [ToEvent(wheel.Value)] }
        });
    }

    private async Task ClickTypedPointAsync(ActionAttempt attempt, CancellationToken token,
        Func<double?, double?, long?, Task<TestingObservation>> observe,
        Func<TestingObservation, (double X, double Y)?> getHit,
        Func<TestingObservation, bool> isCandidate,
        Func<TestingObservation, bool> isAdmitted,
        Func<TestingObservation, TestingObservation, bool> sameTarget,
        bool allowInputBlocked = false, bool allowOwnerHandoff = false)
    {
        TestingObservation beforeCalibration = await observe(null, null, null).ConfigureAwait(false);
        if (!isCandidate(beforeCalibration) || beforeCalibration.Window is not { } originalWindow ||
            beforeCalibration.Wayland is null || getHit(beforeCalibration) is null)
            throw new InvalidOperationException("The typed Wayland target has no current native admission.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation candidate = await observe(null, null, null).ConfigureAwait(false);
        if (!isCandidate(candidate) || candidate.Window is not { } window || candidate.Wayland is not { } wayland ||
            !SamePopupWindow(originalWindow, window) || beforeCalibration.Wayland.Geometry != wayland.Geometry ||
            !sameTarget(beforeCalibration, candidate) || getHit(candidate) is not { } candidateHit)
            throw new InvalidOperationException("The typed Wayland target changed during pointer calibration.");

        (int inputX, int inputY) = map.ToInput(candidateHit.X, candidateHit.Y, wayland.Geometry);
        if (_lastPointer == (inputX, inputY))
        {
            int awayX = inputX <= 65279 ? inputX + 256 : inputX - 256;
            Update(attempt, step => step with
            {
                Phase = "move away before typed target",
                LogicalHitX = candidateHit.X,
                LogicalHitY = candidateHit.Y
            });
            var away = await MoveAndObserveAsync(awayX, inputY, wayland, wayland.InputSequence,
                requireEntry: false, token).ConfigureAwait(false);
            wayland = away.Observation.Wayland ?? wayland;
        }

        Update(attempt, step => step with
        {
            Phase = "move to admitted typed target",
            LogicalHitX = candidateHit.X,
            LogicalHitY = candidateHit.Y
        });
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(inputX, inputY,
            wayland, wayland.InputSequence, requireEntry: true, token, attempt: attempt).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow,
                Wayland: { PointerEntered: true } movedWayland } || movedWindow.Id != window.Id ||
            movedWindow.KeyboardFocused != true || movedWindow.InputBlocked && !allowInputBlocked ||
            movedWindow.PointerX is not { } actualX || movedWindow.PointerY is not { } actualY ||
            Math.Abs(actualX - candidateHit.X) > 1 || Math.Abs(actualY - candidateHit.Y) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted typed target.");

        Update(attempt, step => step with
        {
            Phase = "recheck realised typed target point",
            LogicalHitX = actualX,
            LogicalHitY = actualY
        });
        TestingObservation exact = await observe(actualX, actualY, null).ConfigureAwait(false);
        if (!isAdmitted(exact) ||
            exact.Window is not { } exactWindow || exact.Wayland is not { PointerEntered: true } exactWayland ||
            !SamePopupWindow(movedWindow, exactWindow) || exactWindow.PointerX != actualX || exactWindow.PointerY != actualY ||
            exactWayland.Geometry != movedWayland.Geometry || !sameTarget(candidate, exact))
            throw new InvalidOperationException("The exact delivered Wayland point no longer has the typed target admission.");

        TestingObservation inputCheck = await ObserveAsync(new TestingRequest { AfterInputSequence = movedWayland.InputSequence },
            attempt, token).ConfigureAwait(false);
        if (ReadBatch(inputCheck, movedWayland.InputSequence).Length != 0 ||
            inputCheck is not { Status: "ok", Window: { } inputWindow,
                Wayland: { PointerEntered: true } inputWayland } ||
            !SamePopupWindow(exactWindow, inputWindow) || inputWindow.PointerX != actualX || inputWindow.PointerY != actualY ||
            inputWayland.Geometry != movedWayland.Geometry || inputWayland.InputSequence != movedWayland.InputSequence)
            throw new InvalidOperationException("Wayland input or window state changed after the exact typed hit check.");

        TestingObservation confirmed = await observe(actualX, actualY, null).ConfigureAwait(false);
        if (!isAdmitted(confirmed) || confirmed.Window is not { } confirmedWindow ||
            confirmed.Wayland is not { PointerEntered: true } confirmedWayland ||
            !SamePopupWindow(inputWindow, confirmedWindow) || confirmedWindow.PointerX != actualX ||
            confirmedWindow.PointerY != actualY || confirmedWayland.Geometry != inputWayland.Geometry ||
            !sameTarget(exact, confirmed))
            throw new InvalidOperationException("The typed Wayland admission changed before native input insertion.");

        GubbTestWaylandInput evidence = new("unconfirmed", confirmedWayland.InputSequence, 0x110,
            ToEvent(motion), []);
        Update(attempt, step => step with { Phase = "local Linux typed pointer click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(confirmedWayland);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = (inputX, inputY);
            Update(attempt, step => step with { WaylandInput = evidence });
        }
        await ConfirmTypedButtonPairAsync(confirmedWayland, motion, evidence, attempt, token,
            allowOwnerHandoff).ConfigureAwait(false);
    }

    private async Task ConfirmTypedButtonPairAsync(TestingWaylandObservation before,
        TestingWaylandInputReceipt motion, GubbTestWaylandInput evidence, ActionAttempt attempt, CancellationToken token,
        bool allowOwnerHandoff = false)
    {
        long cursor = before.InputSequence;
        int count = 0;
        bool ownerKeyboardLeft = false;
        bool ownerHandoffConfirmed = false;
        var events = new List<GubbTestWaylandEvent>(2);
        while (count < 2 || allowOwnerHandoff && !ownerHandoffConfirmed)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor }, attempt, token,
                allowBlocked: allowOwnerHandoff)
                .ConfigureAwait(false);
            if (observation.Wayland?.Input is not { Status: "ok" })
            {
                if (allowOwnerHandoff)
                {
                    if (observation.Wayland?.Input is { } unavailableInput)
                        throw new InvalidOperationException($"Wayland input receipts returned '{unavailableInput.Status}' during typed-target click confirmation.");
                    if (observation.Status != "not-ready")
                        throw new InvalidOperationException("Wayland input receipts were unavailable during typed-target click confirmation.");
                }
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            TestingWaylandInputReceipt[] batch = ReadBatch(observation, cursor,
                validateGeometry: !allowOwnerHandoff);
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                if (receipt.Kind == "keyboard-leave" && allowOwnerHandoff && count == 2)
                {
                    ownerKeyboardLeft = true;
                    cursor = receipt.Sequence;
                    continue;
                }
                if (receipt.Kind == "pointer-leave" && allowOwnerHandoff && count == 2)
                {
                    cursor = receipt.Sequence;
                    continue;
                }
                if (receipt.Kind != "pointer-button" || receipt.Code != 0x110 || receipt.Serial is null ||
                    receipt.Time is null || receipt.Down != (count == 0) ||
                    receipt.FixedX != motion.FixedX || receipt.FixedY != motion.FixedY ||
                    receipt.ContentX != motion.ContentX || receipt.ContentY != motion.ContentY ||
                    receipt.Geometry != before.Geometry)
                    throw new InvalidOperationException("Wayland did not report the exact typed-target button down/up pair.");
                events.Add(ToEvent(receipt));
                cursor = receipt.Sequence;
                count++;
                if (count > 2) throw new InvalidOperationException("Wayland reported extra pointer input during the typed-target click.");
            }
            Update(attempt, step => step with { WaylandInput = evidence with { Events = events.ToArray() } });

            if (observation.Status == "not-ready" && allowOwnerHandoff && count == 2)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (allowOwnerHandoff && count == 2)
            {
                if (observation.Status is not ("ok" or "blocked"))
                    throw new InvalidOperationException($"Wayland typed-target click confirmation returned '{observation.Status}'. {observation.Detail}");
                if (ownerKeyboardLeft && IsBlockedOwnerAfterLeave(observation, before))
                {
                    await ConfirmOwnerHandoffAsync(before, cursor, evidence with { Events = events.ToArray() },
                        null, attempt, token).ConfigureAwait(false);
                    ownerHandoffConfirmed = true;
                    continue;
                }
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Wayland typed-target click confirmation returned '{observation.Status}'. {observation.Detail}");
            if (observation.Wayland?.PointerEntered == false || observation.Wayland?.KeyboardEntered == false)
                throw new InvalidOperationException("The Wayland pointer or keyboard left the authenticated surface during the click.");
            if (count < 2) await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        if (!allowOwnerHandoff)
        {
            VerifySameSurface(before);
            Update(attempt, step => step with { WaylandInput = evidence with { Status = "confirmed", Events = events.ToArray() } });
        }
    }

    private async Task<TestingObservation> ObserveComboBoxPopupAsync(string id,
        TestingComboBoxPopupActionTarget? action, TestingComboBoxPopupKeyTarget? key,
        ActionAttempt attempt, CancellationToken token, string? label = null) =>
        await ObserveAsync(new TestingRequest(id, action?.X, action?.Y)
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupActionTarget = action,
            ComboBoxPopupKeyTarget = key,
            ComboBoxPopupLabel = label
        }, attempt, token, allowUnsupported: true, allowBlocked: true, allowClosed: true, recordText: false)
        .ConfigureAwait(false);

    private async Task<TestingObservation> ObserveComboBoxDisclosureAsync(string id,
        double? x, double? y, TestingComboBoxDisclosureTarget? target,
        ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(id, x, y)
        {
            ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxDisclosureTarget = target
        }, attempt, token, allowUnsupported: true, recordText: false).ConfigureAwait(false);

    private async Task<TestingObservation> ObserveCalendarDateAsync(GubbTestCalendarDateLocator locator,
        double? x, double? y, ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(locator.CalendarId, x, y)
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
            CalendarDateTarget = locator.Target
        }, attempt, token, allowUnsupported: true, allowBlocked: true, allowClosed: true, recordText: false)
        .ConfigureAwait(false);

    private static TestingComboBoxPopupActionTarget ToPopupTarget(GubbTestComboBoxPopupRow row, double x, double y) =>
        new(row.OwnerIdentity, row.OwnerAttachment, row.PopupGeneration, row.Index, row.Label, row.RowAttachment,
            row.Left, row.Top, row.Width, row.Height, row.ClipLeft, row.ClipTop, row.ClipWidth, row.ClipHeight,
            row.AncestorClipLeft, row.AncestorClipTop, row.AncestorClipWidth, row.AncestorClipHeight, x, y);

    private static TestingComboBoxDisclosureTarget ToDisclosureTarget(TestingComboBoxDisclosureState state,
        double x, double y) => new(state.OwnerIdentity, state.OwnerAttachment, state.ArrowAttachment,
        state.Left, state.Top, state.Width, state.Height, state.ClipLeft, state.ClipTop,
        state.ClipWidth, state.ClipHeight, state.AncestorClipLeft, state.AncestorClipTop,
        state.AncestorClipWidth, state.AncestorClipHeight, x, y);

    private static bool SameComboDisclosure(TestingObservation first, TestingObservation second)
    {
        TestingComboBoxDisclosureState? left = first.ComboBoxDisclosure;
        TestingComboBoxDisclosureState? right = second.ComboBoxDisclosure;
        return left is not null && right is not null &&
            left.OwnerIdentity == right.OwnerIdentity && left.OwnerAttachment == right.OwnerAttachment &&
            left.ArrowAttachment == right.ArrowAttachment && left.Left == right.Left && left.Top == right.Top &&
            left.Width == right.Width && left.Height == right.Height && left.ClipLeft == right.ClipLeft &&
            left.ClipTop == right.ClipTop && left.ClipWidth == right.ClipWidth && left.ClipHeight == right.ClipHeight &&
            left.AncestorClipLeft == right.AncestorClipLeft && left.AncestorClipTop == right.AncestorClipTop &&
            left.AncestorClipWidth == right.AncestorClipWidth && left.AncestorClipHeight == right.AncestorClipHeight;
    }

    private static bool SameComboPopupAction(TestingObservation first, TestingObservation second)
    {
        TestingComboBoxPopupRow? left = first.ComboBoxPopup?.Action?.Row;
        TestingComboBoxPopupRow? right = second.ComboBoxPopup?.Action?.Row;
        return first.ComboBoxPopup?.OwnerIdentity == second.ComboBoxPopup?.OwnerIdentity &&
            first.ComboBoxPopup?.OwnerAttachment == second.ComboBoxPopup?.OwnerAttachment &&
            first.ComboBoxPopup?.PopupGeneration == second.ComboBoxPopup?.PopupGeneration &&
            left is not null && right is not null && left.Index == right.Index && left.Label == right.Label &&
            left.RowAttachment == right.RowAttachment && left.Left == right.Left && left.Top == right.Top &&
            left.Width == right.Width && left.Height == right.Height && left.ClipLeft == right.ClipLeft &&
            left.ClipTop == right.ClipTop && left.ClipWidth == right.ClipWidth && left.ClipHeight == right.ClipHeight &&
            left.AncestorClipLeft == right.AncestorClipLeft && left.AncestorClipTop == right.AncestorClipTop &&
            left.AncestorClipWidth == right.AncestorClipWidth && left.AncestorClipHeight == right.AncestorClipHeight;
    }

    private static (double X, double Y)? VisibleCalendarHit(TestingGeometry geometry)
    {
        double left = Math.Max(geometry.Left, geometry.ClipLeft);
        double top = Math.Max(geometry.Top, geometry.ClipTop);
        double right = Math.Min(geometry.Left + geometry.Width, geometry.ClipLeft + geometry.ClipWidth);
        double bottom = Math.Min(geometry.Top + geometry.Height, geometry.ClipTop + geometry.ClipHeight);
        return right > left && bottom > top ? ((left + right) / 2, (top + bottom) / 2) : null;
    }

    private static bool IsCalendarPointerAdmission(TestingObservation observation, bool allowPopupBlock,
        bool hitRequired) =>
        observation is { Status: "ok", CalendarDateProtocol: TestingProtocol.CalendarDateProtocolName,
            Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true } window,
            CalendarDateAdmission: { Admitted: true } admission } &&
        (allowPopupBlock || !window.InputBlocked) && (!hitRequired || admission.Hit);

    private static bool SamePopupWindow(TestingWindow first, TestingWindow second) =>
        first.Id == second.Id && first.Host == second.Host && first.Handle == second.Handle &&
        first.Renderer == second.Renderer && first.Frame == second.Frame && first.Scale == second.Scale &&
        first.ContentX == second.ContentX && first.ContentY == second.ContentY &&
        first.ContentWidth == second.ContentWidth && first.ContentHeight == second.ContentHeight &&
        first.PixelWidth == second.PixelWidth && first.PixelHeight == second.PixelHeight;

    private static bool SameMenuHeader(TestingElement? first, TestingElement? second,
        long registration, long attachment) =>
        first is { MenuBarHeader: true, Enabled: true, Visible: true } left &&
        second is { MenuBarHeader: true, Enabled: true, Visible: true } right &&
        left.Id == right.Id && left.Kind == right.Kind && left.Scope == right.Scope &&
        left.MenuBarRegistrationId == registration && right.MenuBarRegistrationId == registration &&
        left.MenuBarAttachment == attachment && right.MenuBarAttachment == attachment &&
        left.Left == right.Left && left.Top == right.Top && left.Width == right.Width && left.Height == right.Height;

    private static GubbTestComboBoxPopupActionResult RefusedPopupAction(TestingObservation observation, long generation)
    {
        string status = observation.Status switch
        {
            "closed" => "refused-closed",
            "blocked" => "refused-blocked",
            "ok" when observation.ComboBoxPopup?.PopupGeneration is long actual && actual != generation => "refused-stale-generation",
            "ok" => "refused-geometry-changed",
            _ => throw new InvalidOperationException($"The Wayland ComboBox popup returned '{observation.Status}'. {observation.Detail}")
        };
        return new(false, status, observation.ComboBoxPopup?.PopupGeneration, observation.Detail ?? observation.ComboBoxPopup?.Action?.Detail);
    }
}
