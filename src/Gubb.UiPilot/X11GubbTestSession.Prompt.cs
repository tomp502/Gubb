using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class X11GubbTestSession
{
    internal Task CheckPromptIsolationAsync(string editorId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(editorId);

        return StartActionAsync(new GubbTestStep("check X11 prompt isolation", editorId),
            (attempt, deadline) => CheckPromptIsolationCoreAsync(editorId, attempt, deadline), token);
    }

    private async Task CheckPromptIsolationCoreAsync(string editorId, ActionAttempt attempt, CancellationToken token)
    {
        var (window, geometry, motion, _) = await MoveToElementAsync(editorId, attempt, token).ConfigureAwait(false);
        if (motion.RootX is not { } rootX || motion.RootY is not { } rootY)
            throw new InvalidOperationException("The X11 editor pointer move did not report root coordinates.");

        TestingObservation keyboardReady = await ObserveKeyboardReadyAsync(attempt, token).ConfigureAwait(false);
        if (keyboardReady.Window is not { } readyWindow || readyWindow.Id != window.Id ||
            keyboardReady.X11 is not { Geometry: { } readyGeometry, Keyboard: { } keyboard } readyX11 ||
            readyGeometry != geometry || readyX11.WindowId != nativeWindowId ||
            readyX11.PointerRootX != rootX || readyX11.PointerRootY != rootY)
            throw new InvalidOperationException("The authenticated editor point or X11 geometry changed before Shift+F8.");

        RequireNoActiveModifiers(keyboard);
        (TestingX11KeyMapping shift, TestingX11KeyMapping f8) = ResolveChord(GubbTestChord.ShiftF8, keyboard);
        long keySequence = readyX11.InputSequence;
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Press([shift.InputCode, f8.InputCode],
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingObservation prompt = await WaitForPromptActionAsync(window, null, attempt, token).ConfigureAwait(false);
        string promptIdentity = prompt.Element!.DialogPartIdentity!;
        TestingX11InputReceipt[] shortcutReceipts = await WaitForKeyReceiptsAsync(window, geometry,
            keySequence, [shift, f8], promptIdentity, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "confirmed Shift+F8 prompt and X11 key receipts",
            X11Input = new GubbTestX11Input("confirmed", keySequence, f8.InputCode, null,
                shortcutReceipts.Select(ToEvent).ToArray())
        });

        TestingObservation beforeWheel = await RequireSamePromptBeforeInputAsync(window, geometry,
            promptIdentity, rootX, rootY, attempt, token).ConfigureAwait(false);
        TestingX11Observation wheelState = beforeWheel.X11!;

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Wheel(horizontal: false, detents: -1,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingX11InputReceipt wheel = await WaitForPromptWheelReceiptAsync(window, geometry,
            wheelState.InputSequence, rootX, rootY, promptIdentity, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "confirmed blocked wheel and retained prompt",
            X11Input = new GubbTestX11Input("confirmed", wheelState.InputSequence, 5, null, [ToEvent(wheel)])
        });

        TestingObservation beforeMenu = await RequireSamePromptBeforeInputAsync(window, geometry,
            promptIdentity, rootX, rootY, attempt, token).ConfigureAwait(false);
        TestingX11KeyboardState menuKeyboard = beforeMenu.X11?.Keyboard ??
            throw new InvalidDataException("The X11 host omitted its active keyboard mapping before Menu.");
        RequireNoActiveModifiers(menuKeyboard);
        TestingX11KeyMapping menu = RequireKeysym(menuKeyboard, 0xFF67, "Menu");
        TestingX11InputReceipt[] menuReceipts = await SendBlockedKeyAsync(window, geometry,
            beforeMenu.X11!.InputSequence, menu, promptIdentity, attempt, token).ConfigureAwait(false);

        TestingObservation beforeEscape = await RequireSamePromptBeforeInputAsync(window, geometry,
            promptIdentity, rootX, rootY, attempt, token).ConfigureAwait(false);
        TestingX11KeyboardState escapeKeyboard = beforeEscape.X11?.Keyboard ??
            throw new InvalidDataException("The X11 host omitted its active keyboard mapping before Escape.");
        RequireNoActiveModifiers(escapeKeyboard);
        TestingX11KeyMapping escape = RequireKeysym(escapeKeyboard, 0xFF1B, "Escape");
        TestingX11InputReceipt[] escapeReceipts = await SendBlockedKeyAsync(window, geometry,
            beforeEscape.X11!.InputSequence, escape, null, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with
        {
            Phase = "complete; prompt action checked before Escape",
            X11Input = new GubbTestX11Input("confirmed", keySequence, escape.InputCode, null,
                shortcutReceipts.Concat([wheel]).Concat(menuReceipts).Concat(escapeReceipts)
                    .Select(ToEvent).ToArray())
        });
    }

    private async Task<TestingObservation> RequireSamePromptBeforeInputAsync(TestingWindow window,
        TestingX11Geometry geometry, string identity, int rootX, int rootY,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation prompt = await WaitForPromptActionAsync(window, identity, attempt, token)
            .ConfigureAwait(false);
        if (prompt.X11 is not { KeyboardFocused: true, Geometry: { } currentGeometry } x11 ||
            x11.WindowId != nativeWindowId || currentGeometry != geometry ||
            x11.PointerRootX != rootX || x11.PointerRootY != rootY)
            throw new InvalidOperationException("The authenticated X11 pointer or window changed before prompt input.");

        return prompt;
    }

    private async Task<TestingObservation> WaitForPromptActionAsync(TestingWindow expectedWindow,
        string? expectedIdentity, ActionAttempt attempt, CancellationToken token)
    {
        var request = new TestingRequest("gubb-dialog-prompt-action")
        {
            DialogPart = "PromptAction",
            DialogLabel = "Cancel",
            DialogActionId = "cancel",
            DialogPartIdentity = expectedIdentity,
            X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
        };

        while (true)
        {
            TestingObservation observation = await ObserveAsync(request, attempt, token, recordText: false)
                .ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not
                {
                    Status: "ok",
                    Window: { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: true } window,
                    Element: { Enabled: true, Visible: true, PromptActionCandidate: true,
                        PromptActionAdmitted: false, PromptActionId: "cancel",
                        DialogPartIdentity: { Length: > 0 and <= 256 } identity } element
                } || window.Id != expectedWindow.Id || window.Handle != expectedWindow.Handle ||
                window.Host != expectedWindow.Host || window.Scale != expectedWindow.Scale ||
                window.PixelWidth != expectedWindow.PixelWidth || window.PixelHeight != expectedWindow.PixelHeight ||
                window.ContentX != expectedWindow.ContentX || window.ContentY != expectedWindow.ContentY ||
                window.ContentWidth != expectedWindow.ContentWidth || window.ContentHeight != expectedWindow.ContentHeight ||
                expectedIdentity is not null && identity != expectedIdentity ||
                element.Id != "gubb-dialog-prompt-action")
                throw new InvalidOperationException("The blocking X11 prompt did not retain its Cancel action.");

            return observation;
        }
    }

    private async Task<TestingX11InputReceipt[]> WaitForKeyReceiptsAsync(TestingWindow window,
        TestingX11Geometry geometry, long afterSequence, TestingX11KeyMapping[] mappings,
        string? expectedPromptIdentity, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveX11Async(new TestingRequest
            {
                AfterInputSequence = afterSequence
            }, attempt, token).ConfigureAwait(false);

            // Escape can retire the prompt before the next layout is ready to report key delivery.
            if (expectedPromptIdentity is null && observation.Status == "not-ready")
            {
                ValidateX11LayoutWait(observation, geometry, window.Id);
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true } currentWindow,
                    X11: { WindowId: var currentWindowId, KeyboardFocused: true,
                        Geometry: { } currentGeometry, Input: { Status: "ok" } inputBatch }
                } || currentWindow.Id != window.Id || currentWindow.Handle != window.Handle ||
                currentWindowId != nativeWindowId || currentGeometry != geometry)
                throw new InvalidOperationException("The authenticated X11 window or geometry changed while waiting for input receipts.");

            if (expectedPromptIdentity is not null)
                await WaitForPromptActionAsync(window, expectedPromptIdentity, attempt, token).ConfigureAwait(false);

            TestingX11InputReceipt[] receipts = inputBatch.Receipts.Where(receipt =>
                receipt.Kind == "keyboard-key" && receipt.WindowId == nativeWindowId &&
                mappings.Any(mapping => receipt.InputCode == mapping.InputCode)).ToArray();
            if (receipts.Length >= mappings.Length * 2)
            {
                RequireCompleteKeySequence(receipts, mappings);
                return receipts;
            }

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingX11InputReceipt[]> SendBlockedKeyAsync(TestingWindow window,
        TestingX11Geometry geometry, long afterSequence, TestingX11KeyMapping mapping,
        string? promptIdentity, ActionAttempt attempt, CancellationToken token)
    {
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Press([mapping.InputCode],
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        return await WaitForKeyReceiptsAsync(window, geometry,
            afterSequence, [mapping], promptIdentity, attempt, token).ConfigureAwait(false);
    }

    private static void RequireCompleteKeySequence(TestingX11InputReceipt[] receipts,
        TestingX11KeyMapping[] mappings)
    {
        int expectedCount = mappings.Length * 2;
        if (receipts.Length != expectedCount)
            throw new InvalidDataException("X11 did not report one complete key press and release for each requested key.");

        (TestingX11KeyMapping Mapping, bool Down)[] expected = mappings.Length switch
        {
            1 => [(mappings[0], true), (mappings[0], false)],
            2 => [(mappings[0], true), (mappings[1], true), (mappings[1], false), (mappings[0], false)],
            _ => throw new ArgumentOutOfRangeException(nameof(mappings))
        };
        for (int index = 0; index < expected.Length; index++)
        {
            TestingX11InputReceipt receipt = receipts[index];
            if (receipt.InputCode != expected[index].Mapping.InputCode ||
                receipt.NativeCode != expected[index].Mapping.NativeCode || receipt.Down != expected[index].Down ||
                index > 0 && receipts[index - 1].Sequence >= receipt.Sequence)
                throw new InvalidDataException("X11 reported a different key order or an incomplete key transition.");
        }
    }

    private async Task<TestingX11InputReceipt> WaitForPromptWheelReceiptAsync(TestingWindow window,
        TestingX11Geometry geometry, long afterSequence, int rootX, int rootY, string promptIdentity,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveX11Async(new TestingRequest
            {
                AfterInputSequence = afterSequence
            }, attempt, token).ConfigureAwait(false);

            if (observation is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true } currentWindow,
                    X11: { WindowId: var currentWindowId, KeyboardFocused: true, Geometry: { } currentGeometry,
                        PointerRootX: { } currentX, PointerRootY: { } currentY, Input: { Status: "ok" } inputBatch }
                } || currentWindow.Id != window.Id || currentWindow.Handle != window.Handle ||
                currentWindowId != nativeWindowId || currentGeometry != geometry || currentX != rootX || currentY != rootY)
                throw new InvalidOperationException("The authenticated X11 pointer or geometry changed during blocked wheel input.");

            await WaitForPromptActionAsync(window, promptIdentity, attempt, token).ConfigureAwait(false);
            TestingX11InputReceipt[] wheels = inputBatch.Receipts.Where(receipt =>
                receipt.Sequence > afterSequence && receipt.Kind == "pointer-wheel" &&
                receipt.WindowId == nativeWindowId && receipt.RootX == rootX && receipt.RootY == rootY).ToArray();
            if (wheels.Length > 1)
                throw new InvalidDataException("X11 reported more than one wheel event for the single requested detent.");
            if (wheels.Length == 1)
            {
                if (wheels[0].NativeCode != 5 || wheels[0].Down != true)
                    throw new InvalidDataException("X11 did not report one wheel-down event at the editor point.");
                return wheels[0];
            }

            if (inputBatch.Receipts.Any(receipt => receipt.Sequence > afterSequence && receipt.Kind == "pointer-wheel"))
                throw new InvalidDataException("X11 reported a wheel event at a different target or direction.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

}
