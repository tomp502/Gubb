using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal enum GubbTestX11ContextKey
{
    ShiftF10,
    Menu,
    F10,
    ControlMenu
}

internal sealed partial class X11GubbTestSession
{
    internal Task PressContextKeyAsync(GubbTestX11ContextKey key, CancellationToken token,
        string? requiredFocusedElementId = null) =>
        StartActionAsync(new GubbTestStep("press X11 context-menu key", key.ToString()),
            (attempt, deadline) => PressContextKeyCoreAsync(key, requiredFocusedElementId, attempt, deadline), token);

    internal Task HoldMenuKeyAsync(TimeSpan duration, CancellationToken token)
    {
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromSeconds(2))
            throw new ArgumentOutOfRangeException(nameof(duration));

        return StartActionAsync(new GubbTestStep("hold X11 Menu key", "menu-target"),
            (attempt, deadline) => HoldMenuKeyCoreAsync(duration, attempt, deadline), token);
    }

    private async Task PressContextKeyCoreAsync(GubbTestX11ContextKey key, string? requiredFocusedElementId,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before;
        if (requiredFocusedElementId is null)
        {
            before = await ObserveKeyboardReadyAsync(attempt, token).ConfigureAwait(false);
        }
        else
        {
            if (key != GubbTestX11ContextKey.F10)
                throw new ArgumentException("A focused-element guard is supported only for the F10 menu-bar return.", nameof(requiredFocusedElementId));

            before = await ObserveAsync(new TestingRequest(requiredFocusedElementId)
            {
                X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
            }, attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
            if (before is not
                {
                    Status: "ok", Window: { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: true } window,
                    Element: { Enabled: true, Visible: true, Focused: true, MenuBarHeader: true },
                    X11: { KeyboardFocused: true, Keyboard: not null }
                } || window.Id != windowId || before.Element.Id != requiredFocusedElementId)
                throw new InvalidOperationException("The exact focused File header is not in X11 menu-bar mode; no F10 key was sent.");
        }

        TestingX11KeyboardState keyboard = before.X11!.Keyboard!;
        RequireNoActiveModifiers(keyboard);

        (TestingX11KeyMapping mapping, TestingX11KeyMapping? modifier) = ResolveContextKey(key, keyboard);
        uint[] inputCodes = modifier is { } activeModifier
            ? [activeModifier.InputCode, mapping.InputCode]
            : [mapping.InputCode];
        long afterSequence = before.X11.InputSequence;
        var evidence = new GubbTestX11Input("unconfirmed", afterSequence, mapping.InputCode, null, []);

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Press(inputCodes, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingX11InputReceipt[] receipts = await WaitForKeyPressAsync(mapping, modifier, afterSequence,
            attempt, token, openingContextMenu: key is GubbTestX11ContextKey.ShiftF10 or GubbTestX11ContextKey.Menu,
            allowMenuBarMode: key == GubbTestX11ContextKey.F10,
            requireMenuBarExit: requiredFocusedElementId is not null).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "complete",
            X11Input = evidence with { Status = "confirmed", Events = receipts.Select(ToEvent).ToArray() }
        });
    }

    private async Task HoldMenuKeyCoreAsync(TimeSpan duration, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveKeyboardReadyAsync(attempt, token).ConfigureAwait(false);
        TestingX11KeyboardState keyboard = before.X11!.Keyboard!;
        RequireNoActiveModifiers(keyboard);
        TestingX11KeyMapping menuKey = RequireKeysym(keyboard, 0xFF67, "Menu");
        long afterSequence = before.X11.InputSequence;
        var evidence = new GubbTestX11Input("unconfirmed", afterSequence, menuKey.InputCode, null, []);

        Exception? failure = null;
        TestingObservation? heldObservation = null;
        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.KeyDown(menuKey.InputCode,
                    (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }

            await Task.Delay(duration, token).ConfigureAwait(false);
            heldObservation = await ObserveX11Async(new TestingRequest
            {
                AfterInputSequence = afterSequence,
                MenuProtocol = TestingProtocol.MenuV1
            }, attempt, token).ConfigureAwait(false);

            if (heldObservation.Window is not { Host: "X11", KeyboardFocused: true } heldWindow ||
                heldWindow.Id != windowId || heldObservation.Menu is null)
                throw new InvalidOperationException("The context menu did not remain open while the X11 Menu key was held.");
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (input.IsKeyDown(menuKey.InputCode))
            {
                try
                {
                    lock (InputGate)
                    {
                        input.KeyUp(menuKey.InputCode,
                            (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                    }
                }
                catch (Exception cleanupError)
                {
                    if (failure is not null)
                        throw new AggregateException("X11 Menu key input and release both failed.", failure, cleanupError);
                    throw;
                }
            }
        }

        TestingObservation released;
        TestingX11InputBatch batch;
        TestingX11InputReceipt[] receipts;
        while (true)
        {
            released = await ObserveX11Async(new TestingRequest
            {
                AfterInputSequence = afterSequence,
                MenuProtocol = TestingProtocol.MenuV1
            }, attempt, token).ConfigureAwait(false);
            batch = released.X11?.Input ??
                throw new InvalidDataException("The X11 host omitted the held Menu key input receipts.");
            receipts = batch.Receipts.Where(receipt =>
                receipt.Kind == "keyboard-key" && receipt.WindowId == nativeWindowId &&
                receipt.InputCode == menuKey.InputCode).ToArray();
            if (receipts.Length >= 2 && receipts[^1].Down == false)
                break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        if (released.Window is not { Host: "X11", KeyboardFocused: true } releasedWindow ||
            releasedWindow.Id != windowId || released.Menu is not { } releasedMenu ||
            heldObservation?.Menu is not { } heldMenu || !MatchesMenuIdentity(releasedMenu, heldMenu))
            throw new InvalidOperationException("The context menu changed or closed when the held X11 Menu key was released.");

        if (batch.Status != "ok" || batch.OldestRetainedSequence > afterSequence + 1)
            throw new InvalidDataException("The X11 host did not retain the complete held Menu key input sequence.");

        if (receipts[0].Down != true || receipts[^1].Down != false ||
            receipts.Any(receipt => receipt.NativeCode != menuKey.NativeCode || receipt.Down is null))
            throw new InvalidDataException("The X11 host did not report a complete held Menu key press and release.");

        for (int index = 1; index < receipts.Length - 1; index += 2)
        {
            if (index + 1 >= receipts.Length - 1 || receipts[index].Down != false ||
                receipts[index + 1].Down != true || receipts[index].Time is not { } releaseTime ||
                receipts[index + 1].Time != releaseTime)
                throw new InvalidDataException("The X11 held Menu key contained an input transition other than a same-time autorepeat release/press pair.");
        }

        Update(attempt, step => step with
        {
            Phase = receipts.Count(receipt => receipt.Down == true) > 1
                ? "complete; X11 repeated the held Menu key"
                : "complete; no X11 key repeat observed during the hold",
            X11Input = evidence with { Status = "confirmed", Events = receipts.Select(ToEvent).ToArray() }
        });
    }

    private static (TestingX11KeyMapping Mapping, TestingX11KeyMapping? Modifier) ResolveContextKey(
        GubbTestX11ContextKey key, TestingX11KeyboardState keyboard) => key switch
        {
            GubbTestX11ContextKey.ShiftF10 =>
                (RequireKeysym(keyboard, 0xFFC7, "F10"), RequireKeysym(keyboard, 0xFFE1, "left Shift")),
            GubbTestX11ContextKey.Menu => (RequireKeysym(keyboard, 0xFF67, "Menu"), null),
            GubbTestX11ContextKey.F10 => (RequireKeysym(keyboard, 0xFFC7, "F10"), null),
            GubbTestX11ContextKey.ControlMenu =>
                (RequireKeysym(keyboard, 0xFF67, "Menu"), RequireKeysym(keyboard, 0xFFE3, "left Control")),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
}
