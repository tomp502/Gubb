using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class X11GubbTestSession
{
    protected override async Task<GubbTestWindowGeometry> ResizeRightEdgeCoreAsync(double targetContentWidth,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveX11CaptionAsync(attempt, token).ConfigureAwait(false);
        TestingWindow window = before.Window!;
        TestingX11Observation x11 = before.X11!;
        TestingX11Geometry geometry = x11.Geometry;
        if (x11.FrameChrome is not { Maximised: false, Border: >= 3, PressedButton: 0 } ||
            input.IsPointerButtonDown || input.IsMiddleButtonDown)
            throw new InvalidOperationException("X11 resize requires a restored Gubb frame with a free pointer.");

        double delta = targetContentWidth - window.ContentWidth;
        if (Math.Abs(delta) <= 1 || Math.Abs(delta) > 160)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "Drag the X11 edge by more than one and at most 160 pixels.");

        int edgeX = geometry.WindowRootX + geometry.WindowWidth - 2;
        int y = geometry.WindowRootY + geometry.WindowHeight / 2;
        int endX = edgeX + (int)Math.Round(delta);
        if (endX < 0 || endX >= geometry.DisplayWidth - 1)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "The X11 drag would leave the display.");

        void MoveTo(int x)
        {
            (int inputX, int inputY) = ToInputCoordinates(x, y, geometry.DisplayWidth, geometry.DisplayHeight);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.Move(inputX, inputY);
            }
        }

        Update(attempt, step => step with
        {
            Phase = "verify X11 right edge",
            ExpectedProcessId = processId,
            TargetWidth = targetContentWidth,
            ScreenHitX = edgeX,
            ScreenHitY = y
        });
        MoveTo(edgeX);
        long sequence = await WaitForPointerPositionAsync(window, geometry, edgeX, y, attempt, token)
            .ConfigureAwait(false);
        var request = new TestingRequest { AfterInputSequence = sequence };
        try
        {
            Update(attempt, step => step with { Phase = "press X11 right edge" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }

            while (true)
            {
                TestingObservation observed = await ObserveAsync(request, attempt, token, recordText: false)
                    .ConfigureAwait(false);
                if (IsAllowedLayoutWait(observed, geometry, window.Id))
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (observed is not { Status: "ok", X11: { Input: { Status: "ok" } batch } pressed } ||
                    pressed.Geometry != geometry || pressed.WindowId != x11.WindowId)
                    throw new InvalidOperationException("The authenticated X11 window changed before the resize drag.");

                if (batch.Receipts.FirstOrDefault(item => item.Kind == "pointer-button") is { Down: not null } down)
                {
                    if (down.Down != true || down.InputCode != 0x110 || down.WindowId != x11.WindowId ||
                        !MatchesPointerPoint(down, geometry, edgeX, y))
                        throw new InvalidOperationException("The left press missed the authenticated X11 right edge.");
                    Update(attempt, step => step with
                    {
                        Phase = "drag X11 right edge",
                        X11Input = new GubbTestX11Input("edge-press-confirmed", sequence, 0x110, null, [ToEvent(down)])
                    });
                    break;
                }
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }

            MoveTo(endX);
            // The window manager takes the pointer grab. Query its root position before releasing
            // so this also works when the manager defers ConfigureNotify until button-up.
            while (true)
            {
                TestingObservation observed = await ObserveAsync(new TestingRequest(), attempt, token, recordText: false)
                    .ConfigureAwait(false);
                if (observed.X11 is { PointerRootX: int x, PointerRootY: int actualY } moved &&
                    moved.WindowId == x11.WindowId && Math.Abs(x - endX) <= 1 && Math.Abs(actualY - y) <= 1)
                    break;
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (InputGate)
            {
                if (input.IsPointerButtonDown)
                    input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
        }

        if (attempt.Step.AttemptedInputEvents != 2 || attempt.Step.InsertedInputEvents != 2)
            throw new InvalidOperationException("X11 resize did not insert one pointer press and release.");
        Update(attempt, step => step with { Phase = "wait for committed X11 width" });
        while (true)
        {
            TestingObservation after = await ObserveX11CaptionAsync(attempt, token).ConfigureAwait(false);
            TestingWindow resized = after.Window!;
            if (after.X11!.FrameChrome!.Maximised || resized.PixelHeight != window.PixelHeight ||
                after.X11.Geometry.WindowRootX != geometry.WindowRootX)
                throw new InvalidOperationException("The right-edge drag changed the X11 frame, height or left edge.");
            if (resized.PixelWidth != window.PixelWidth)
            {
                if (Math.Sign(resized.ContentWidth - window.ContentWidth) != Math.Sign(delta))
                    throw new InvalidOperationException("The X11 width changed in the wrong direction.");
                GubbTestWindowGeometry result = await ReadWindowGeometryCoreAsync(resized, attempt, token)
                    .ConfigureAwait(false);
                SaveWindowInfo(resized, 0, processId);
                Update(attempt, step => step with
                {
                    Phase = "complete",
                    Status = "resized",
                    ObservedText = $"content {window.ContentWidth:R}×{window.ContentHeight:R} -> {result.ContentWidth:R}×{result.ContentHeight:R}"
                });
                return result;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task<GubbTestScreenshot> CaptureScreenshotCoreAsync(
        GubbTestWindowGeometry expectedGeometry, ActionAttempt attempt, CancellationToken token)
    {
        if (expectedGeometry.Host != "X11" || expectedGeometry.Handle != 0 ||
            expectedGeometry.ProcessId != processId || nativeWindowId is not > 0)
            throw new InvalidOperationException("Surface pixel capture requires the exact authenticated X11 main window and process.");

        Update(attempt, step => step with { Phase = "capture rendered X11 surface pixels" });
        bool binaryPayloadPending = false;
        try
        {
            var request = new TestingRequest
            {
                SurfaceScreenshotProtocol = TestingProtocol.SurfaceScreenshotProtocolName
            };
            TestingObservation observation;
            while (true)
            {
                observation = await ExchangePipeAsync(request, token).ConfigureAwait(false);
                if (!IsLayoutWait(observation))
                    break;

                if (observation.Window is { } waitingWindow &&
                    (waitingWindow.Id != expectedGeometry.Id || waitingWindow.Host != "X11" ||
                     waitingWindow.Handle != 0 || waitingWindow.Renderer != expectedGeometry.Renderer))
                    throw new InvalidOperationException("The X11 surface screenshot readiness wait changed the authenticated window.");
                if (observation.X11 is { } waitingX11 && waitingX11.WindowId != nativeWindowId)
                    throw new InvalidOperationException("The X11 surface screenshot readiness wait changed the authenticated XID.");

                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }

            binaryPayloadPending = observation.Status == "ok";
            if (observation.Status != "ok" || observation.Window is not { Host: "X11", Handle: 0 } window ||
                observation.X11 is not { } x11 || observation.SurfaceScreenshot is not { } metadata)
                throw new InvalidOperationException($"X11 surface screenshot returned '{observation.Status}'. {observation.Detail}");

            ValidateWindow(window, x11);
            if (x11.WindowId != nativeWindowId || window.Id != expectedGeometry.Id ||
                window.Renderer != expectedGeometry.Renderer ||
                window.Renderer is not ("Vulkan" or "OpenGL" or "Software") ||
                window.PixelWidth != expectedGeometry.PixelWidth || window.PixelHeight != expectedGeometry.PixelHeight ||
                x11.Geometry.WindowWidth != expectedGeometry.PixelWidth ||
                x11.Geometry.WindowHeight != expectedGeometry.PixelHeight ||
                metadata.Width != expectedGeometry.PixelWidth || metadata.Height != expectedGeometry.PixelHeight ||
                metadata.Format != "bgra8-premultiplied" ||
                metadata.ByteLength != checked(metadata.Width * metadata.Height * 4) ||
                metadata.ByteLength > TestingProtocol.MaximumSurfaceScreenshotBytes)
                throw new InvalidDataException("The rendered X11 pixels do not match the authenticated XID, window geometry or pixel format.");

            var pixels = new byte[metadata.ByteLength];
            await TestingProtocol.ReadSurfacePixelsAsync(pipe, pixels, token).ConfigureAwait(false);
            binaryPayloadPending = false;
            return new GubbTestScreenshot(metadata.Width, metadata.Height, pixels,
                PremultipliedAlpha: true, RoundedFrameCorners: metadata.RoundedFrameCorners);
        }
        catch
        {
            if (binaryPayloadPending)
                pipeSynchronized = false;
            throw;
        }
    }
}
