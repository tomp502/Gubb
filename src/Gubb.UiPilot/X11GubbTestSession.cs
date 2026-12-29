using System.Diagnostics;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class X11GubbTestSession(Stream pipe, uint processId, string marker, TimeSpan actionTimeout,
    CancellationToken lifetime, Func<string, string> clean, LinuxUInputDevice input)
    : GubbTestSession(actionTimeout, lifetime, clean)
{
    private string? windowId;
    private uint? nativeWindowId;
    private GubbTestX11WindowInfo? x11WindowInfo;
    private bool closeShortcutAttempted;
    private bool pipeSynchronized = true;

    internal override GubbTestX11WindowInfo? X11WindowInfo => x11WindowInfo;
    internal override bool PipeSynchronized => pipeSynchronized;

    internal override async Task WaitForReadyAsync(CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(
                new TestingRequest { X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName }, null, token)
                .ConfigureAwait(false);
            if (observation is
                {
                    Status: "ok",
                    Window: { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: false } window,
                    X11: { KeyboardFocused: true } x11
                })
            {
                ValidateWindow(window, x11);
                SaveWindowInfo(window, 0, processId);
                windowId = window.Id;
                nativeWindowId = x11.WindowId;
                return;
            }

            if (observation.Status is not ("not-ready" or "ok"))
                throw new InvalidOperationException($"Linux X11 readiness returned '{observation.Status}'. {observation.Detail}");

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token) =>
        ExchangePipeAsync(request, token);

    private async Task<TestingObservation> ExchangePipeAsync(TestingRequest request, CancellationToken token)
    {
        try
        {
            await TestingProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
            return await TestingProtocol.ReadAsync<TestingObservation>(pipe, token).ConfigureAwait(false);
        }
        catch
        {
            pipeSynchronized = false;
            throw;
        }
    }

    protected override void ObserveWindow(TestingRequest request, TestingObservation observation)
    {
        if (observation.Window is not { } window || observation.X11 is not { } x11)
            return;

        ValidateWindow(window, x11);
        if (windowId is not null && window.Id != windowId || nativeWindowId is uint expected && x11.WindowId != expected)
            throw new InvalidOperationException("The authenticated X11 window changed during the local Linux run.");

        windowId ??= window.Id;
        nativeWindowId ??= x11.WindowId;
        x11WindowInfo = new GubbTestX11WindowInfo(x11.WindowId, x11.Geometry.WindowRootX,
            x11.Geometry.WindowRootY, x11.Geometry.WindowWidth, x11.Geometry.WindowHeight,
            x11.Geometry.DisplayWidth, x11.Geometry.DisplayHeight, x11.KeyboardFocused,
            x11.PointerInside, x11.InputSequence);
    }

    private void ValidateWindow(TestingWindow window, TestingX11Observation x11)
    {
        if (x11.WindowId == 0 || window.Host != "X11" || window.Handle != 0 ||
            x11.Marker != marker || x11.RequestedTitle != marker || x11.TitleRevision != 0 ||
            window.Scale != 1 ||
            x11.Geometry.WindowWidth != window.PixelWidth || x11.Geometry.WindowHeight != window.PixelHeight ||
            x11.Geometry.DisplayWidth <= 0 || x11.Geometry.DisplayHeight <= 0 ||
            x11.Geometry.WindowRootX < 0 || x11.Geometry.WindowRootY < 0 ||
            (long)x11.Geometry.WindowRootX + x11.Geometry.WindowWidth > x11.Geometry.DisplayWidth ||
            (long)x11.Geometry.WindowRootY + x11.Geometry.WindowHeight > x11.Geometry.DisplayHeight)
            throw new InvalidOperationException("The observed X11 window, title marker or root display geometry changed.");
    }

    protected override Task<GubbTestWindowGeometry> ReadWindowGeometryCoreAsync(TestingWindow window,
        ActionAttempt attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (window.Host != "X11" || window.Handle != 0 || window.Id != windowId ||
            x11WindowInfo is not { WindowId: > 0 })
            throw new InvalidOperationException("Geometry is not from the authenticated X11 window.");

        Update(attempt, step => step with { Phase = "verify committed X11 main-window geometry" });
        return Task.FromResult(new GubbTestWindowGeometry(window.Id, window.Handle, processId,
            window.Host, window.Renderer, window.Frame, window.Scale, window.ContentWidth,
            window.ContentHeight, window.PixelWidth, window.PixelHeight, window.Revision)
        {
            ThemeAppearance = window.ThemeAppearance
        });
    }

    protected override async Task ClickAsync(string? id, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token,
        bool requireMenuHeader = false, long? expectedMenuRegistrationId = null,
        long? expectedMenuAttachment = null, GubbTestDataGridCellLocator? dataGridCell = null)
    {
        if (id is null || dialogToken is not null || dialogPart is not null || dialogLabel is not null ||
            dataGridCell is not null)
            throw new NotSupportedException("X11 UiPilot currently supports ordinary main-window element clicks only.");

        var (window, geometry, motion, _) = await MoveToElementAsync(id, attempt, token, requireMenuHeader,
            expectedMenuRegistrationId, expectedMenuAttachment).ConfigureAwait(false);
        long inputSequence = motion.Sequence;
        int clickRootX = motion.RootX!.Value;
        int clickRootY = motion.RootY!.Value;
        Update(attempt, step => step with { ScreenHitX = clickRootX, ScreenHitY = clickRootY });

        var initial = new GubbTestX11Input("unconfirmed", inputSequence, 0x110,
            ToEvent(motion), Array.Empty<GubbTestX11Event>());
        Update(attempt, step => step with { X11Input = initial });

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingX11InputReceipt[] buttonEvents = await WaitForButtonClickAsync(window, geometry,
            clickRootX, clickRootY, inputSequence, attempt, token, requireMenuHeader).ConfigureAwait(false);
        GubbTestX11Input evidence = initial with
        {
            Status = "confirmed",
            Events = buttonEvents.Select(ToEvent).ToArray()
        };
        Update(attempt, step => step with { X11Input = evidence, Phase = "complete" });
    }

    protected override async Task MovePointerToCoreAsync(string id, TimeSpan duration, ActionAttempt attempt,
        CancellationToken token)
    {
        if (duration != TimeSpan.Zero)
            throw new NotSupportedException("X11 supports an immediate pointer move only.");

        var (_, _, motion, afterSequence) = await MoveToElementAsync(id, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "complete",
            ScreenHitX = motion.RootX,
            ScreenHitY = motion.RootY,
            X11Input = new GubbTestX11Input("confirmed", afterSequence, 0, ToEvent(motion), [])
        });
    }

    private async Task<(TestingWindow Window, TestingX11Geometry Geometry, TestingX11InputReceipt Motion, long AfterSequence)>
        MoveToElementAsync(string id, ActionAttempt attempt, CancellationToken token,
            bool requireMenuHeader = false, long? expectedMenuRegistrationId = null,
            long? expectedMenuAttachment = null)
    {
        TestingObservation selected = await ResolveClickAsync(id, attempt, token).ConfigureAwait(false);
        if (selected is not
            {
                Status: "ok",
                Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                Element: { Enabled: true, Visible: true, HitX: double hitX, HitY: double hitY } element,
                X11: { KeyboardFocused: true, Geometry: { } geometry } x11
            } || element.Id != id)
            throw new InvalidOperationException("The selected X11 element has no fresh focused-window hit point.");

        if (requireMenuHeader && (!element.MenuBarHeader || expectedMenuRegistrationId is null ||
            expectedMenuAttachment is null || element.MenuBarRegistrationId != expectedMenuRegistrationId ||
            element.MenuBarAttachment != expectedMenuAttachment))
            throw new InvalidOperationException("The X11 menu header changed before the pointer move.");

        (int targetRootX, int targetRootY) = GetRootHitPoint(window, geometry, hitX, hitY);
        (int inputX, int inputY) = ToInputCoordinates(targetRootX, targetRootY,
            geometry.DisplayWidth, geometry.DisplayHeight);
        long inputSequence = x11.InputSequence;

        if (x11.PointerRootX is not int currentRootX || x11.PointerRootY is not int currentRootY)
            throw new InvalidOperationException("X11 did not report the current root pointer position; no click was sent.");
        if (currentRootX == targetRootX && currentRootY == targetRootY)
        {
            (int awayRootX, int awayRootY) = ChooseAwayPoint(targetRootX, targetRootY,
                geometry.DisplayWidth, geometry.DisplayHeight);
            (int awayInputX, int awayInputY) = ToInputCoordinates(awayRootX, awayRootY,
                geometry.DisplayWidth, geometry.DisplayHeight);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.Move(awayInputX, awayInputY);
            }
            inputSequence = await WaitForPointerPositionAsync(window, geometry, awayRootX, awayRootY,
                attempt, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with
        {
            Phase = "move local Linux uinput pointer to X11 target",
            LogicalHitX = hitX,
            LogicalHitY = hitY,
            ScreenHitX = targetRootX,
            ScreenHitY = targetRootY
        });

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Move(inputX, inputY);
        }

        TestingX11InputReceipt motion = await WaitForPointerMotionAsync(id, window, element, geometry,
            targetRootX, targetRootY, inputSequence, attempt, token).ConfigureAwait(false);
        return (window, geometry, motion, inputSequence);
    }

    protected override async Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveX11CaptionAsync(attempt, token).ConfigureAwait(false);
        TestingWindow window = before.Window!;
        TestingX11Observation x11 = before.X11!;
        TestingX11FrameChrome frame = x11.FrameChrome!;
        if (window.Frame != "Gubb-drawn" || frame.Buttons.All(button => button.Button != 2))
            throw new InvalidOperationException("The authenticated X11 window has no current Gubb-drawn Maximise button.");

        TestingX11FrameButtonBounds bounds = frame.Buttons.Single(button => button.Button == 2);
        int targetRootX = checked(x11.Geometry.WindowRootX + (int)Math.Round(bounds.Left + bounds.Width / 2));
        int targetRootY = checked(x11.Geometry.WindowRootY + (int)Math.Round(bounds.Top + bounds.Height / 2));
        (int inputX, int inputY) = ToInputCoordinates(targetRootX, targetRootY,
            x11.Geometry.DisplayWidth, x11.Geometry.DisplayHeight);
        long inputSequence = x11.InputSequence;
        Update(attempt, step => step with
        {
            Phase = "move local Linux uinput pointer to current X11 Maximise button",
            LogicalHitX = bounds.Left + bounds.Width / 2,
            LogicalHitY = bounds.Top + bounds.Height / 2,
            ScreenHitX = targetRootX,
            ScreenHitY = targetRootY
        });

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Move(inputX, inputY);
        }

        TestingX11InputReceipt motion = await WaitForCaptionHitAsync(window, x11.Geometry, frame,
            targetRootX, targetRootY, inputSequence, attempt, token).ConfigureAwait(false);
        inputSequence = motion.Sequence;
        var evidence = new GubbTestX11Input("unconfirmed", inputSequence, 0x110,
            ToEvent(motion), Array.Empty<GubbTestX11Event>());
        Update(attempt, step => step with { X11Input = evidence, Phase = "click current X11 Maximise button" });

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingX11InputReceipt[] click = await WaitForCaptionClickAsync(window, targetRootX,
            targetRootY, inputSequence, attempt, token).ConfigureAwait(false);
        bool expectedMaximised = !frame.Maximised;
        TestingObservation after = await WaitForCaptionStateAsync(window, x11.Geometry,
            expectedMaximised, click[^1].Sequence, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = evidence with
            {
                Status = "confirmed",
                Events = [ToEvent(motion), .. click.Select(ToEvent)]
            },
            Phase = "complete",
            Status = "caption-maximise-toggle-verified"
        });
        return new GubbTestCaptionButtonActionReceipt(window.Id, 0, GubbTestCaptionButton.Maximise,
            frame.Maximised, after.X11!.FrameChrome!.Maximised, false, -1, -1,
            attempt.Step.AttemptedInputEvents, attempt.Step.InsertedInputEvents);
    }

    private async Task<TestingObservation> ObserveX11CaptionAsync(ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { Host: "X11", Handle: 0, KeyboardFocused: true,
                    InputBlocked: false } window,
                X11: { KeyboardFocused: true, FrameChrome: { } frame } x11 } &&
                window.Id == windowId && x11.WindowId == nativeWindowId && frame.Buttons.Length != 0)
                return observation;
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"The authenticated X11 caption observation failed: {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingX11InputReceipt> WaitForCaptionHitAsync(TestingWindow expectedWindow,
        TestingX11Geometry expectedGeometry, TestingX11FrameChrome expectedFrame, int targetRootX,
        int targetRootY, long afterSequence, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = afterSequence },
                attempt, token, recordText: false).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                X11: { PointerRootX: int rootX, PointerRootY: int rootY, Input: { Status: "ok" } inputBatch,
                    FrameChrome: { } frame } x11 } && window.Id == expectedWindow.Id &&
                x11.WindowId == nativeWindowId && x11.Geometry == expectedGeometry &&
                Math.Abs(rootX - targetRootX) <= 1 && Math.Abs(rootY - targetRootY) <= 1 &&
                frame.Maximised == expectedFrame.Maximised && frame.LayoutRevision == expectedFrame.LayoutRevision &&
                frame.FrameButton == 2)
            {
                TestingX11InputReceipt? motion = inputBatch.Receipts.LastOrDefault(receipt =>
                    receipt.Kind == "pointer-motion" && receipt.WindowId == nativeWindowId &&
                    receipt.RootX is int x && receipt.RootY is int y &&
                    Math.Abs(x - targetRootX) <= 1 && Math.Abs(y - targetRootY) <= 1);
                if (motion is { } receipt) return receipt;
            }
            else if (observation.Status is not ("ok" or "not-ready"))
            {
                throw new InvalidOperationException("The X11 caption layout or focused window changed before the Maximise click.");
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingX11InputReceipt[]> WaitForCaptionClickAsync(TestingWindow expectedWindow,
        int targetRootX, int targetRootY, long afterSequence,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = afterSequence },
                attempt, token, recordText: false).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                X11: { Input: { Status: "ok" } inputBatch } x11 } &&
                window.Id == expectedWindow.Id && x11.WindowId == nativeWindowId)
            {
                TestingX11InputReceipt[] events = inputBatch.Receipts.Where(receipt =>
                    receipt.Kind == "pointer-button" && receipt.WindowId == nativeWindowId &&
                    receipt.InputCode == 0x110 && receipt.RootX is int rootX && receipt.RootY is int rootY &&
                    Math.Abs(rootX - targetRootX) <= 1 && Math.Abs(rootY - targetRootY) <= 1).ToArray();
                if (events.Length >= 2)
                {
                    TestingX11InputReceipt[] click = events.TakeLast(2).ToArray();
                    if (click[0].Down != true || click[1].Down != false || click[0].Sequence >= click[1].Sequence)
                        throw new InvalidOperationException("X11 did not report an ordered physical left-button click on the Maximise hit point.");
                    return click;
                }
            }
            else if (observation.Status is not ("ok" or "not-ready"))
            {
                throw new InvalidOperationException("The authenticated X11 window changed during caption click delivery.");
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> WaitForCaptionStateAsync(TestingWindow expectedWindow,
        TestingX11Geometry previousGeometry, bool expectedMaximised, long afterSequence,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = afterSequence },
                attempt, token, recordText: false).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                X11: { Input: { Status: "ok" }, FrameChrome: { } frame } x11 } &&
                window.Id == expectedWindow.Id && x11.WindowId == nativeWindowId && frame.Maximised == expectedMaximised)
            {
                if (expectedMaximised && (x11.Geometry.WindowWidth <= previousGeometry.WindowWidth ||
                    x11.Geometry.WindowHeight <= previousGeometry.WindowHeight))
                    throw new InvalidOperationException("The X11 WM reported Maximise without enlarging the Gubb window.");
                if (!expectedMaximised && (x11.Geometry.WindowWidth >= previousGeometry.WindowWidth ||
                    x11.Geometry.WindowHeight >= previousGeometry.WindowHeight))
                    throw new InvalidOperationException("The X11 WM reported Restore without returning the Gubb window from its maximised size.");
                return observation;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException("The X11 WM state observation failed while toggling the Gubb caption.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingX11InputReceipt> WaitForPointerMotionAsync(string id, TestingWindow expectedWindow,
        TestingElement expectedElement, TestingX11Geometry expectedGeometry, int targetRootX, int targetRootY, long afterSequence,
        ActionAttempt attempt, CancellationToken token)
    {
        double requestedContentX = targetRootX - expectedGeometry.WindowRootX - expectedWindow.ContentX;
        double requestedContentY = targetRootY - expectedGeometry.WindowRootY - expectedWindow.ContentY;

        while (true)
        {
            TestingObservation observation = await ObserveTargetAsync(new TestingRequest(id, requestedContentX, requestedContentY)
            {
                AfterInputSequence = afterSequence
            }, attempt, token, recordText: false).ConfigureAwait(false);

            bool allowedLayoutWait = observation.Status == "not-ready" && observation.LayoutWaitAllowed == true;
            if (allowedLayoutWait)
            {
                ValidateX11LayoutWait(observation, expectedGeometry, expectedWindow.Id);

                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (!IsSamePointerTarget(observation, expectedWindow, expectedElement, expectedGeometry))
                throw new InvalidOperationException("The selected X11 target or committed window changed during pointer motion; no click was sent.");

            TestingX11InputBatch inputBatch = observation.X11!.Input!;

            if (observation.X11 is not { PointerRootX: int currentRootX, PointerRootY: int currentRootY } ||
                Math.Abs(currentRootX - targetRootX) > 1 || Math.Abs(currentRootY - targetRootY) > 1)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            TestingX11InputReceipt? motion = inputBatch.Receipts
                .Where(receipt => receipt.Kind == "pointer-motion" && receipt.WindowId == nativeWindowId)
                .Select(receipt => (TestingX11InputReceipt?)receipt)
                .LastOrDefault();
            if (motion is { } current)
            {
                if (!MatchesPointerPixel(current, expectedGeometry, currentRootX, currentRootY))
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }

                if (currentRootX == targetRootX && currentRootY == targetRootY)
                {
                    if (observation.Element is { HitX: double hitX, HitY: double hitY } &&
                        hitX == requestedContentX && hitY == requestedContentY)
                        return current;

                    throw new InvalidOperationException("The requested X11 pointer pixel no longer hits the selected element; no click was sent.");
                }

                double actualContentX = currentRootX - expectedGeometry.WindowRootX - expectedWindow.ContentX;
                double actualContentY = currentRootY - expectedGeometry.WindowRootY - expectedWindow.ContentY;
                TestingObservation actualHit = await ObserveTargetAsync(new TestingRequest(id, actualContentX, actualContentY)
                {
                    AfterInputSequence = current.Sequence
                }, attempt, token, recordText: false).ConfigureAwait(false);

                if (!IsSamePointerTarget(actualHit, expectedWindow, expectedElement, expectedGeometry) ||
                    actualHit.Element is not { HitX: double actualHitX, HitY: double actualHitY } ||
                    actualHit.X11 is not { PointerRootX: int pinnedRootX, PointerRootY: int pinnedRootY } ||
                    actualHitX != actualContentX || actualHitY != actualContentY ||
                    pinnedRootX != currentRootX || pinnedRootY != currentRootY)
                    throw new InvalidOperationException("The actual rounded X11 pointer pixel no longer hits the selected element; no click was sent.");

                return current;
            }

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool IsSamePointerTarget(TestingObservation observation, TestingWindow expectedWindow,
        TestingElement expectedElement, TestingX11Geometry expectedGeometry)
    {
        if (observation is not
            {
                Status: "ok",
                Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                Element: { Enabled: true, Visible: true } element,
                X11: { KeyboardFocused: true, Geometry: { } geometry, Input: { Status: "ok" } }
            })
            return false;

        bool sameWindow = window.Id == expectedWindow.Id && window.Handle == expectedWindow.Handle &&
            window.Revision == expectedWindow.Revision && geometry == expectedGeometry;
        bool sameElement = element.Id == expectedElement.Id && element.Kind == expectedElement.Kind &&
            element.Scope == expectedElement.Scope && element.Left == expectedElement.Left &&
            element.Top == expectedElement.Top && element.Width == expectedElement.Width &&
            element.Height == expectedElement.Height;
        bool sameMenu = element.MenuBarHeader == expectedElement.MenuBarHeader &&
            element.MenuBarRegistrationId == expectedElement.MenuBarRegistrationId &&
            element.MenuBarAttachment == expectedElement.MenuBarAttachment;

        return sameWindow && sameElement && sameMenu;
    }

    private async Task<TestingX11InputReceipt[]> WaitForButtonClickAsync(TestingWindow expectedWindow,
        TestingX11Geometry expectedGeometry, int targetRootX, int targetRootY, long afterSequence,
        ActionAttempt attempt, CancellationToken token, bool openingMenu)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                AfterInputSequence = afterSequence
            }, attempt, token, recordText: false).ConfigureAwait(false);

            if (IsAllowedLayoutWait(observation, expectedGeometry, expectedWindow.Id))
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true } window,
                    X11: { PointerInside: true, KeyboardFocused: true, Geometry: { } geometry,
                        Input: { Status: "ok" } inputBatch }
                } || window.Id != expectedWindow.Id || window.Handle != expectedWindow.Handle)
                throw new InvalidOperationException("The authenticated X11 window lost focus or changed during click delivery.");
            if (geometry != expectedGeometry)
                throw new InvalidOperationException("The X11 window or display geometry changed during click delivery.");

            TestingX11InputReceipt[] buttonEvents = inputBatch.Receipts.Where(receipt =>
                receipt.Kind == "pointer-button" && receipt.WindowId == nativeWindowId &&
                receipt.InputCode == 0x110 && MatchesPointerPixel(receipt, expectedGeometry, targetRootX, targetRootY))
                .ToArray();
            if (buttonEvents.Length >= 2)
            {
                TestingX11InputReceipt[] click = buttonEvents.TakeLast(2).ToArray();
                if (click[0].Down != true || click[1].Down != false || click[0].Sequence >= click[1].Sequence)
                    throw new InvalidOperationException("The X11 server did not report a complete left-button click.");

                if (window.InputBlocked && !openingMenu)
                {
                    if (buttonEvents.Length != 2)
                        throw new InvalidOperationException("The blocked X11 opener received more than one left-button click pair.");
                    await RequirePublicAnchoredPopupAsync(expectedWindow, expectedGeometry,
                        attempt, token).ConfigureAwait(false);
                }

                return click;
            }

            if (buttonEvents.Length == 1 && buttonEvents[0].Down == true)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (buttonEvents.Length != 0)
                throw new InvalidOperationException("The X11 server reported only part of the left-button click.");
            if (window.InputBlocked && !openingMenu)
                throw new InvalidOperationException("The X11 window blocked input before the click's left-button press was observed.");

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task RequirePublicAnchoredPopupAsync(TestingWindow expectedWindow,
        TestingX11Geometry expectedGeometry, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                AnchoredPopupRootIdentity = 0
            }, attempt, token, recordText: false).ConfigureAwait(false);

            if (observation.Status == "not-ready" && observation.LayoutWaitAllowed == true)
            {
                ValidateX11LayoutWait(observation, null, expectedWindow.Id);
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is
                {
                    Status: "ok",
                    Window: { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: false } window,
                    AnchoredPopupRootIdentity: > 0,
                    X11: { KeyboardFocused: true, Geometry: { } geometry } x11
                } && window.Id == expectedWindow.Id && x11.WindowId == nativeWindowId &&
                geometry == expectedGeometry)
                return;

            throw new InvalidOperationException("The X11 click blocked its owner without opening a current public anchored popup.");
        }
    }

    private async Task<long> WaitForPointerPositionAsync(TestingWindow expectedWindow,
        TestingX11Geometry expectedGeometry, int targetRootX, int targetRootY,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveTargetAsync(new TestingRequest
            {
                AfterInputSequence = null
            }, attempt, token, recordText: false).ConfigureAwait(false);

            if (IsAllowedLayoutWait(observation, expectedGeometry, expectedWindow.Id))
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true, InputBlocked: false } window,
                    X11: { KeyboardFocused: true, Geometry: { } geometry,
                        PointerRootX: int rootX, PointerRootY: int rootY }
                } || window.Id != expectedWindow.Id || window.Handle != expectedWindow.Handle)
                throw new InvalidOperationException("The X11 window lost focus while positioning the pointer.");

            if (geometry != expectedGeometry)
                throw new InvalidOperationException("The X11 window or display geometry changed while moving the pointer.");

            if (Math.Abs(rootX - targetRootX) <= 1 && Math.Abs(rootY - targetRootY) <= 1)
                return observation.X11!.InputSequence;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task PressAsync(GubbTestKey key, ushort code, string? dialogToken,
        ActionAttempt attempt, CancellationToken token, Action? beforeDelivery = null)
    {
        if (dialogToken is not null)
            throw new NotSupportedException("X11 UiPilot does not currently support scoped dialog keyboard input.");

        TestingObservation before = await ObserveKeyboardReadyAsync(attempt, token).ConfigureAwait(false);
        TestingX11Observation x11 = before.X11!;
        RequireNoActiveModifiers(x11.Keyboard!);
        ResolvedKey resolved = ResolveKey(key, x11.Keyboard!);
        TestingX11KeyMapping mapping = resolved.Key;
        uint[] inputCodes = resolved.Modifier is { } modifier
            ? [modifier.InputCode, mapping.InputCode]
            : [mapping.InputCode];
        long afterSequence = x11.InputSequence;
        var evidence = new GubbTestX11Input("unconfirmed", afterSequence, mapping.InputCode, null,
            Array.Empty<GubbTestX11Event>());

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            beforeDelivery?.Invoke();
            input.Press(inputCodes, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        bool allowVerifiedPopupRetirement = attempt.AnchoredPopupRootIdentity is > 0 &&
            key is GubbTestKey.Space or GubbTestKey.Escape;
        TestingX11InputReceipt[] receipts = await WaitForKeyPressAsync(mapping, resolved.Modifier, afterSequence,
            attempt, token, allowVerifiedRetiredPopup: allowVerifiedPopupRetirement).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "complete",
            X11Input = evidence with { Status = "confirmed", Events = receipts.Select(ToEvent).ToArray() }
        });
    }

    private async Task<TestingX11InputReceipt[]> WaitForKeyPressAsync(TestingX11KeyMapping mapping,
        TestingX11KeyMapping? modifier, long afterSequence, ActionAttempt attempt, CancellationToken token,
        TestingMenuSnapshot? dismissingMenu = null, bool allowVerifiedRetiredPopup = false,
        bool openingContextMenu = false, bool allowMenuBarMode = false, bool requireMenuBarExit = false)
    {
        (uint NativeCode, uint InputCode, bool Down)[] expectedEvents = modifier is { } shift
            ? [(shift.NativeCode, shift.InputCode, true),
               (mapping.NativeCode, mapping.InputCode, true),
               (mapping.NativeCode, mapping.InputCode, false),
               (shift.NativeCode, shift.InputCode, false)]
            : [(mapping.NativeCode, mapping.InputCode, true),
               (mapping.NativeCode, mapping.InputCode, false)];

        var request = new TestingRequest
        {
            AfterInputSequence = afterSequence,
            X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName,
            MenuProtocol = dismissingMenu is null && !openingContextMenu && !allowMenuBarMode
                ? null : TestingProtocol.MenuV1
        };
        while (true)
        {
            TestingObservation observation = await ObserveAsync(request, attempt, token, recordText: false,
                    allowVerifiedRetiredPopup: allowVerifiedRetiredPopup)
                .ConfigureAwait(false);

            if (observation.Status == "not-ready" && (openingContextMenu || allowMenuBarMode))
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation.Status == "not-ready" && observation.LayoutWaitAllowed == true)
            {
                ValidateX11LayoutWait(observation, null, windowId);
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            bool retiredPopup = observation.Status == "retired-popup" && allowVerifiedRetiredPopup &&
                attempt.AnchoredPopupRootIdentity is > 0;
            if (observation is not
                {
                    Window: { Host: "X11", Handle: 0, KeyboardFocused: true } window,
                    X11: { KeyboardFocused: true, Input: { Status: "ok" } inputBatch }
                } || window.Id != windowId || observation.Status != "ok" && !retiredPopup)
                throw new InvalidOperationException("The authenticated X11 window lost keyboard focus or changed during key delivery.");

            TestingX11InputReceipt[] keyEvents = inputBatch.Receipts.Where(receipt =>
                receipt.Kind == "keyboard-key" && receipt.WindowId == nativeWindowId &&
                (receipt.InputCode == mapping.InputCode || modifier is { } activeModifier &&
                    receipt.InputCode == activeModifier.InputCode))
                .ToArray();

            // A shortcut can open a menu before Xorg delivers the key release.
            if (window.InputBlocked && openingContextMenu)
            {
                if (observation.Menu is not { HeaderId: null, HasOpenSubmenu: false } ||
                    !keyEvents.Any(e => e.InputCode == mapping.InputCode && e.Down == true))
                    throw new InvalidOperationException("Another input owner blocked the X11 context key.");
            }
            else if (window.InputBlocked && allowMenuBarMode)
            {
                if (observation.Menu is not null)
                    throw new InvalidOperationException("F10 opened a popup instead of entering or leaving menu-bar focus mode.");
                if (requireMenuBarExit)
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
            }
            else if (window.InputBlocked)
            {
                if (dismissingMenu is null || keyEvents.Length != 0)
                    throw new InvalidOperationException("The X11 window blocked input during key delivery.");
                if (observation.Menu is not { EscapeAdmission: true } menu || !MatchesMenuIdentity(menu, dismissingMenu))
                    throw new InvalidOperationException("The X11 menu changed while waiting for Escape.");
            }

            if (keyEvents.Length >= expectedEvents.Length)
            {
                TestingX11InputReceipt[] key = keyEvents.Take(expectedEvents.Length).ToArray();
                for (int index = 0; index < expectedEvents.Length; index++)
                {
                    if (key[index].NativeCode != expectedEvents[index].NativeCode ||
                        key[index].InputCode != expectedEvents[index].InputCode ||
                        key[index].Down != expectedEvents[index].Down)
                        throw new InvalidOperationException("The X11 server did not report the selected active-layout key sequence.");
                }
                if (retiredPopup && (window.InputBlocked || keyEvents.Length != expectedEvents.Length ||
                    inputBatch.Receipts.Count(receipt => receipt.Kind == "keyboard-key") != expectedEvents.Length))
                    throw new InvalidOperationException("The X11 popup retired without one complete, unblocked key press and release.");
                return key;
            }

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ObserveKeyboardReadyAsync(ActionAttempt? attempt, CancellationToken token)
    {
        while (true)
        {
            TestingRequest request = new()
            {
                X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
            };
            TestingObservation observation = attempt is null
                ? await ObserveAsync(request, null, token, recordText: false).ConfigureAwait(false)
                : await ObserveTargetAsync(request, attempt, token, recordText: false).ConfigureAwait(false);
            if (observation is
                {
                    Status: "ok",
                    Window: { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: false } window,
                    X11: { KeyboardFocused: true, Keyboard: not null }
                } && window.Id == windowId)
                return observation;

            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"X11 keyboard readiness returned '{observation.Status}'. {observation.Detail}");

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private bool IsAllowedLayoutWait(TestingObservation observation, TestingX11Geometry expectedGeometry,
        string expectedWindowId)
    {
        if (observation.Status != "not-ready" || observation.LayoutWaitAllowed != true)
            return false;

        ValidateX11LayoutWait(observation, expectedGeometry, expectedWindowId);
        return true;
    }

    private void ValidateX11LayoutWait(TestingObservation observation, TestingX11Geometry? expectedGeometry,
        string? expectedWindowId)
    {
        if (observation.X11 is not { } x11 || x11.WindowId != nativeWindowId ||
            expectedGeometry is { } geometry && x11.Geometry != geometry ||
            observation.Window is { } window &&
            (window is not { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: false } ||
             expectedWindowId is not null && window.Id != expectedWindowId))
            throw new InvalidOperationException("The authenticated X11 window changed during an allowed layout wait.");
    }

    protected override async Task RequestMainWindowCloseCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        if (closeShortcutAttempted)
            throw new InvalidOperationException("The X11 close shortcut was already attempted; it will not be replayed.");

        TestingObservation before = await ObserveKeyboardReadyAsync(attempt, token).ConfigureAwait(false);
        TestingX11Observation x11 = before.X11!;
        RequireNoActiveModifiers(x11.Keyboard!);
        TestingX11KeyMapping alt = RequireKeysym(x11.Keyboard!, 0xFFE9, "left Alt");
        TestingX11KeyMapping f4 = RequireKeysym(x11.Keyboard!, 0xFFC1, "F4");
        if (before.Window is not
            { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: false } window || window.Id != windowId)
            throw new NotSupportedException("The active X11 keyboard layout does not admit a plain physical Alt+F4 close; no close shortcut was sent.");

        closeShortcutAttempted = true;
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.PressCloseShortcut((attempted, inserted) => RecordInsertion(attempt, attempted, inserted),
                alt.InputCode, f4.InputCode);
        }

        Update(attempt, step => step with
        {
            Phase = "X11 window-manager Alt+F4 close request",
            Status = "window-manager-close-requested",
            X11Input = new GubbTestX11Input("window-manager-close-requested", x11.InputSequence,
                f4.InputCode, null, Array.Empty<GubbTestX11Event>())
        });
    }

    internal override async Task RequestCleanupCloseAsync(CancellationToken token)
    {
        if (closeShortcutAttempted) throw new InvalidOperationException("The X11 close shortcut was already attempted.");
        TestingObservation before = await ObserveKeyboardReadyAsync(null, token).ConfigureAwait(false);
        TestingX11KeyboardState keyboard = before.X11!.Keyboard!;
        RequireNoActiveModifiers(keyboard);
        TestingX11KeyMapping alt = RequireKeysym(keyboard, 0xFFE9, "left Alt");
        TestingX11KeyMapping f4 = RequireKeysym(keyboard, 0xFFC1, "F4");
        token.ThrowIfCancellationRequested();
        closeShortcutAttempted = true;
        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            input.PressCloseShortcut(null, alt.InputCode, f4.InputCode);
        }
    }

    protected override Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null || dialogPart is not null || dialogLabel is not null)
            return Unsupported();
        return TypeTextCoreAsync(id, text, attempt, token);
    }

    private async Task TypeTextCoreAsync(string? id, string text, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation initial = await ObserveKeyboardReadyAsync(id, attempt, token).ConfigureAwait(false);
        string? targetKind = null;
        if (id is not null || attempt.ExactTarget is not null)
        {
            if (initial.Element is not { Kind: "TextBox" or "TextEditor", Enabled: true, Visible: true, Focused: true } element)
                throw new InvalidOperationException("Typing requires the exact enabled, visible TextBox or TextEditor to have focus.");
            if (id is not null && element.Id != id)
                throw new InvalidOperationException("Typing requires the exact enabled, visible TextBox or TextEditor to have focus.");

            targetKind = element.Kind;
        }
        if (targetKind is not null)
            initial = await ObserveKeyboardReadyAsync(id, attempt, token, targetKind).ConfigureAwait(false);
        TestingControlState? expectedControlState = targetKind == "TextBox"
            ? initial.ControlState ?? throw new InvalidDataException("The X11 host omitted the typed TextBox identity.")
            : null;
        TestingTextEditorInputFocusState? expectedEditorFocus = targetKind == "TextEditor"
            ? initial.TextEditorInputFocus ?? throw new InvalidDataException("The X11 host omitted the typed TextEditor focus identity.")
            : null;
        TestingX11KeyboardState keyboard = initial.X11!.Keyboard!;
        if (keyboard.CapsLock || keyboard.NumLock || keyboard.ScrollLock)
            throw new NotSupportedException("X11 text input requires Caps Lock, Num Lock and Scroll Lock to be off; no text was inserted.");

        var events = new List<GubbTestX11Event>();
        for (int index = 0; index < text.Length; index++)
        {
            TestingObservation before = index == 0 ? initial : await ObserveKeyboardReadyAsync(id, attempt, token,
                targetKind, expectedControlState, expectedEditorFocus).ConfigureAwait(false);
            keyboard = before.X11!.Keyboard!;
            if (keyboard.CapsLock || keyboard.NumLock || keyboard.ScrollLock)
                throw new NotSupportedException("X11 text input requires Caps Lock, Num Lock and Scroll Lock to stay off; no further text was sent.");
            ResolvedKey resolved = ResolveTextCharacter(text[index], keyboard);
            TestingX11InputReceipt[] receipts = await SendResolvedKeyAsync(resolved, before.X11.InputSequence,
                attempt, token, "local Linux X11 uinput text").ConfigureAwait(false);
            events.AddRange(receipts.Select(ToEvent));
        }

        Update(attempt, step => step with
        {
            Phase = "complete",
            X11Input = new GubbTestX11Input("confirmed", events.Count == 0 ? initial.X11!.InputSequence : events[0].Sequence - 1,
                events.Count == 0 ? 0 : checked((uint)events[^1].InputCode!.Value), null, events.ToArray())
        });
    }

    protected override async Task PressChordAsync(GubbTestChord chord, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null) throw new NotSupportedException("X11 UiPilot does not support scoped dialog keyboard input.");
        TestingObservation before = await ObserveKeyboardReadyAsync(attempt, token).ConfigureAwait(false);
        TestingX11KeyboardState keyboard = before.X11!.Keyboard!;
        RequireNoActiveModifiers(keyboard);
        (TestingX11KeyMapping modifier, TestingX11KeyMapping key) = ResolveChord(chord, keyboard);
        TestingX11InputReceipt[] receipts = await SendResolvedKeyAsync(
            new ResolvedKey(key, modifier), before.X11.InputSequence, attempt, token,
            "local Linux X11 uinput key chord").ConfigureAwait(false);
        Update(attempt, step => step with
        {
            Phase = "complete",
            X11Input = new GubbTestX11Input("confirmed", before.X11.InputSequence, key.InputCode, null,
                receipts.Select(ToEvent).ToArray())
        });
    }

    private async Task<TestingX11InputReceipt[]> SendResolvedKeyAsync(ResolvedKey resolved, long afterSequence,
        ActionAttempt attempt, CancellationToken token, string phase, TestingMenuSnapshot? dismissingMenu = null)
    {
        TestingX11KeyMapping mapping = resolved.Key;
        TestingX11KeyMapping? modifier = resolved.Modifier;
        uint[] inputCodes = modifier is { } activeModifier
            ? [activeModifier.InputCode, mapping.InputCode]
            : [mapping.InputCode];
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            input.Press(inputCodes, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        Update(attempt, step => step with { Phase = phase });
        return await WaitForKeyPressAsync(mapping, modifier, afterSequence, attempt, token, dismissingMenu)
            .ConfigureAwait(false);
    }

    private async Task<TestingObservation> ObserveKeyboardReadyAsync(string? id, ActionAttempt attempt,
        CancellationToken token, string? textTargetKind = null, TestingControlState? expectedControlState = null,
        TestingTextEditorInputFocusState? expectedEditorFocus = null)
    {
        while (true)
        {
            TestingRequest request = new(id)
            {
                X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName,
                ControlStateProtocol = textTargetKind == "TextBox" ? TestingProtocol.ControlStateProtocolName : null,
                TextEditorScrollProtocol = textTargetKind == "TextEditor"
                    ? TestingProtocol.TextEditorScrollDriverProtocolName : null
            };
            TestingObservation observation = await ObserveTargetAsync(request, attempt, token, recordText: false).ConfigureAwait(false);
            if (observation is
                {
                    Status: "ok",
                    Window: { Host: "X11", Handle: 0, KeyboardFocused: true, InputBlocked: false } window,
                    X11: { KeyboardFocused: true, Keyboard: { } keyboard }
                } && window.Id == windowId)
            {
                RequireNoActiveModifiers(keyboard);
                if (textTargetKind is not null)
                {
                    if (observation.Element is not { Enabled: true, Visible: true, Focused: true } element)
                        throw new InvalidOperationException("The exact X11 text target is no longer the focused enabled control.");
                    if (id is not null && element.Id != id)
                        throw new InvalidOperationException("The exact X11 text target is no longer the focused enabled control.");
                    if (element.Kind is not ("TextBox" or "TextEditor"))
                        throw new InvalidOperationException("The exact X11 text target is no longer the focused enabled control.");
                    if (textTargetKind == "TextBox")
                    {
                        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName ||
                            observation.ControlState is not
                                { Identity: > 0, Attachment: > 0, Enabled: true, Visible: true, Focused: true, TextReadOnly: false } state ||
                            expectedControlState is { } expected &&
                            (state.Identity != expected.Identity || state.Attachment != expected.Attachment))
                            throw new InvalidOperationException("The X11 TextBox changed identity or is no longer writable and focused.");
                    }
                    if (textTargetKind == "TextEditor")
                    {
                        if (observation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName ||
                            observation.TextEditorInputFocus is not
                                { ElementIdentity: > 0, ElementAttachment: > 0, Focused: true, IsReadOnly: false } editorFocus ||
                            expectedEditorFocus is { } expected &&
                            (editorFocus.ElementIdentity != expected.ElementIdentity ||
                             editorFocus.ElementAttachment != expected.ElementAttachment))
                            throw new InvalidOperationException("The X11 TextEditor changed identity or is no longer writable and focused.");
                    }
                }
                return observation;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"X11 keyboard readiness returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override Task WheelDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestDataGridWheelAxis axis, int detents, ActionAttempt attempt, CancellationToken token) => Unsupported();

    protected override Task DoubleClickDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token) => Unsupported();

    protected override Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell,
        string text, ActionAttempt attempt, CancellationToken token) => Unsupported();

    protected override Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel,
        int detents, ActionAttempt attempt, CancellationToken token) => Unsupported();

    protected override async Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null)
            throw new NotSupportedException("X11 menu Escape requires the main window.");

        TestingObservation before = await ObserveX11Async(new TestingRequest { MenuProtocol = TestingProtocol.MenuV1 },
            attempt, token).ConfigureAwait(false);
        if (before is not { Status: "ok", MenuProtocol: TestingProtocol.MenuV1,
                Window: { KeyboardFocused: true }, X11: { KeyboardFocused: true, Keyboard: { } keyboard } x11,
                Menu: { EscapeAdmission: true, HasOpenSubmenu: false } menu } ||
            !MatchesMenuIdentity(menu, expected))
            throw new InvalidOperationException("The focused X11 menu changed before Escape.");

        RequireNoActiveModifiers(keyboard);
        ResolvedKey escape = ResolveKey(GubbTestKey.Escape, keyboard);
        TestingX11InputReceipt[] events = await SendResolvedKeyAsync(escape, x11.InputSequence,
            attempt, token, "dismiss X11 menu", expected).ConfigureAwait(false);
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("confirmed", x11.InputSequence, escape.Key.InputCode,
                null, events.Select(ToEvent).ToArray())
        });
    }

    protected override Task RequestOwnedWindowCloseCoreAsync(TestingOwnedWindowScope scope,
        ActionAttempt attempt, CancellationToken token) => Unsupported();

    private async Task<TestingObservation> ObserveX11Async(TestingRequest request, ActionAttempt? attempt,
        CancellationToken token) => await ObserveAsync(request with
        {
            X11KeyboardProtocol = TestingProtocol.X11KeyboardProtocolName
        }, attempt, token, recordText: false).ConfigureAwait(false);

    private static (int RootX, int RootY) GetRootHitPoint(TestingWindow window,
        TestingX11Geometry geometry, double hitX, double hitY)
    {
        double rootX = geometry.WindowRootX + window.ContentX + hitX;
        double rootY = geometry.WindowRootY + window.ContentY + hitY;
        if (!double.IsFinite(rootX) || !double.IsFinite(rootY) ||
            rootX < 0 || rootY < 0 || rootX >= geometry.DisplayWidth || rootY >= geometry.DisplayHeight)
            throw new InvalidOperationException("The current X11 click point is outside the authenticated display geometry.");
        return (checked((int)Math.Round(rootX)), checked((int)Math.Round(rootY)));
    }

    private static (int X, int Y) ToInputCoordinates(int rootX, int rootY, int displayWidth, int displayHeight) =>
        (checked((int)Math.Round(rootX * 65535d / Math.Max(1, displayWidth - 1))),
         checked((int)Math.Round(rootY * 65535d / Math.Max(1, displayHeight - 1))));

    private static (int X, int Y) ChooseAwayPoint(int x, int y, int displayWidth, int displayHeight)
    {
        if (displayWidth < 3 || displayHeight < 3)
            throw new InvalidOperationException("The authenticated X11 display is too small to establish a distinct pointer position.");

        int awayX = x + 8 < displayWidth ? x + 8 : Math.Max(0, x - 8);
        int awayY = y + 8 < displayHeight ? y + 8 : Math.Max(0, y - 8);
        if (awayX == x && awayY == y)
            throw new InvalidOperationException("X11 could not choose a pointer position distinct from the requested click point.");
        return (awayX, awayY);
    }

    private static bool MatchesPointerPoint(TestingX11InputReceipt receipt,
        TestingX11Geometry geometry, int rootX, int rootY) =>
        receipt.RootX is int actualRootX && receipt.RootY is int actualRootY &&
        receipt.WindowX is int actualWindowX && receipt.WindowY is int actualWindowY &&
        Math.Abs(actualRootX - rootX) <= 1 && Math.Abs(actualRootY - rootY) <= 1 &&
        Math.Abs(actualWindowX - (rootX - geometry.WindowRootX)) <= 1 &&
        Math.Abs(actualWindowY - (rootY - geometry.WindowRootY)) <= 1;

    private static bool MatchesPointerPixel(TestingX11InputReceipt receipt,
        TestingX11Geometry geometry, int rootX, int rootY) =>
        receipt.RootX == rootX && receipt.RootY == rootY &&
        receipt.WindowX == rootX - geometry.WindowRootX && receipt.WindowY == rootY - geometry.WindowRootY;

    private static GubbTestX11Event ToEvent(TestingX11InputReceipt receipt) =>
        new(receipt.Sequence, receipt.Kind, receipt.WindowId, receipt.NativeCode, receipt.InputCode,
            receipt.Down, receipt.RootX, receipt.RootY, receipt.WindowX, receipt.WindowY);

    private static ResolvedKey ResolveKey(GubbTestKey key, TestingX11KeyboardState keyboard)
    {
        uint? keysym = key switch
        {
            GubbTestKey.Enter => 0xFF0D, GubbTestKey.Escape => 0xFF1B, GubbTestKey.Tab => 0xFF09,
            GubbTestKey.Left => 0xFF51, GubbTestKey.Up => 0xFF52, GubbTestKey.Right => 0xFF53,
            GubbTestKey.Down => 0xFF54, GubbTestKey.Home => 0xFF50, GubbTestKey.End => 0xFF57,
            GubbTestKey.F2 => 0xFFBF, GubbTestKey.PageUp => 0xFF55, GubbTestKey.PageDown => 0xFF56,
            GubbTestKey.Backspace => 0xFF08, GubbTestKey.F3 => 0xFFC0, GubbTestKey.F6 => 0xFFC3,
            GubbTestKey.F8 => 0xFFC5, _ => null
        };
        if (key == GubbTestKey.Digit7) return RequireText(keyboard, "7", "Digit7");
        if (key == GubbTestKey.Z) return RequireText(keyboard, "z", "Z");
        if (key == GubbTestKey.Space) return RequireText(keyboard, " ", "Space");
        if (keysym is null)
            throw new NotSupportedException($"The X11 keyboard action '{key}' is not supported.");
        TestingX11KeyMapping? match = keyboard.Keys.FirstOrDefault(candidate => candidate.Keysym == keysym);
        if (match is not { NativeCode: > 0 })
            throw new NotSupportedException($"The active X11 keymap does not map '{key}' to the required key.");
        return new ResolvedKey(match.Value, null);
    }

    private static ResolvedKey ResolveTextCharacter(char character, TestingX11KeyboardState keyboard)
    {
        if (character is < '\u0020' or > '\u007E')
            throw new NotSupportedException("X11 UiPilot text input supports printable ASCII only; no further text was sent.");

        string text = character.ToString();
        TestingX11KeyMapping? direct = keyboard.Keys
            .Where(candidate => candidate.Text == text)
            .Select(candidate => (TestingX11KeyMapping?)candidate)
            .FirstOrDefault();
        if (direct is { NativeCode: > 0 })
            return new ResolvedKey(direct.Value, null);

        TestingX11KeyMapping? shifted = keyboard.Keys
            .Where(candidate => candidate.ShiftedText == text)
            .Select(candidate => (TestingX11KeyMapping?)candidate)
            .FirstOrDefault();
        if (shifted is not { NativeCode: > 0 })
            throw new NotSupportedException($"The active X11 keymap cannot type U+{(int)character:X4}; no further text was sent.");
        return new ResolvedKey(shifted.Value, RequireKeysym(keyboard, 0xFFE1, "left Shift"));
    }

    private static (TestingX11KeyMapping Modifier, TestingX11KeyMapping Key) ResolveChord(
        GubbTestChord chord, TestingX11KeyboardState keyboard)
    {
        bool shift = chord is GubbTestChord.ShiftEnter or GubbTestChord.ShiftTab or GubbTestChord.ShiftF8 or
            GubbTestChord.ShiftF3 or GubbTestChord.ShiftHome or GubbTestChord.ShiftEnd;
        TestingX11KeyMapping key = chord switch
        {
            GubbTestChord.ControlF or GubbTestChord.ControlS or GubbTestChord.ControlZ or GubbTestChord.ControlY or
            GubbTestChord.ControlA or GubbTestChord.ControlC or GubbTestChord.ControlX or GubbTestChord.ControlV =>
                RequireLetterChord(chord, keyboard),
            GubbTestChord.ShiftEnter => RequireKeysym(keyboard, 0xFF0D, "Enter"),
            GubbTestChord.ShiftTab => RequireKeysym(keyboard, 0xFF09, "Tab"),
            GubbTestChord.ShiftF8 => RequireKeysym(keyboard, 0xFFC5, "F8"),
            GubbTestChord.ShiftF3 => RequireKeysym(keyboard, 0xFFC0, "F3"),
            GubbTestChord.ShiftHome => RequireKeysym(keyboard, 0xFF50, "Home"),
            GubbTestChord.ShiftEnd => RequireKeysym(keyboard, 0xFF57, "End"),
            _ => throw new NotSupportedException($"The X11 keyboard chord '{chord}' is not supported; no key was sent.")
        };
        return (RequireKeysym(keyboard, shift ? 0xFFE1u : 0xFFE3u, shift ? "left Shift" : "left Control"), key);
    }

    private static TestingX11KeyMapping RequireLetterChord(GubbTestChord chord, TestingX11KeyboardState keyboard)
    {
        char letter = chord switch
        {
            GubbTestChord.ControlF => 'f', GubbTestChord.ControlS => 's', GubbTestChord.ControlZ => 'z',
            GubbTestChord.ControlY => 'y', GubbTestChord.ControlA => 'a', GubbTestChord.ControlC => 'c',
            GubbTestChord.ControlX => 'x', GubbTestChord.ControlV => 'v',
            _ => throw new ArgumentOutOfRangeException(nameof(chord))
        };
        TestingX11KeyMapping? match = keyboard.Keys
            .Where(candidate => candidate.Text.Length == 1 && char.ToLowerInvariant(candidate.Text[0]) == letter)
            .Select(candidate => (TestingX11KeyMapping?)candidate)
            .FirstOrDefault();
        if (match is not { NativeCode: > 0 })
            throw new NotSupportedException($"The active X11 keymap has no physical '{letter}' key.");
        return match.Value;
    }

    private static ResolvedKey RequireText(TestingX11KeyboardState keyboard, string text, string key)
    {
        TestingX11KeyMapping? match = keyboard.Keys
            .Where(candidate => candidate.Text == text)
            .Select(candidate => (TestingX11KeyMapping?)candidate)
            .FirstOrDefault();
        if (match is { NativeCode: > 0 }) return new ResolvedKey(match.Value, null);

        match = keyboard.Keys
            .Where(candidate => candidate.ShiftedText == text)
            .Select(candidate => (TestingX11KeyMapping?)candidate)
            .FirstOrDefault();
        if (match is not { NativeCode: > 0 })
            throw new NotSupportedException($"The active X11 keymap cannot type '{key}' without a modifier mapping.");
        return new ResolvedKey(match.Value, RequireKeysym(keyboard, 0xFFE1, "left Shift"));
    }

    private static TestingX11KeyMapping RequireKeysym(TestingX11KeyboardState keyboard, uint keysym, string key)
    {
        TestingX11KeyMapping? match = keyboard.Keys
            .Where(candidate => candidate.Keysym == keysym)
            .Select(candidate => (TestingX11KeyMapping?)candidate)
            .FirstOrDefault();
        if (match is not { NativeCode: > 0 })
            throw new NotSupportedException($"The active X11 keymap does not provide a physical '{key}' key.");
        return match.Value;
    }

    private static void RequireNoActiveModifiers(TestingX11KeyboardState keyboard)
    {
        if (keyboard.Shift || keyboard.Control || keyboard.Alt || keyboard.Super || keyboard.LevelThree)
            throw new InvalidOperationException("X11 UiPilot requires all physical modifiers to be released before an action.");
    }

    private readonly record struct ResolvedKey(TestingX11KeyMapping Key, TestingX11KeyMapping? Modifier);

    private static Task Unsupported() => Task.FromException(new NotSupportedException("This X11 UiPilot operation is not yet supported."));
}
