using Gubb.UiPilot;

internal static class CaptionActionsCase
{
    internal static Task RunXpAsync(GubbTestApp app, CancellationToken token) => RunAsync(app, windows7: false, token);

    internal static Task RunWindows7Async(GubbTestApp app, CancellationToken token) => RunAsync(app, windows7: true, token);

    private static async Task RunAsync(GubbTestApp app, bool windows7, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry startingGeometry = await window.ReadGeometryAsync(token);
        bool wayland = startingGeometry.Host == "Wayland";
        if (!(wayland
                ? startingGeometry.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal)
                : startingGeometry.Frame == "Gubb-drawn") ||
            wayland && startingGeometry.Handle != 0 || !wayland && startingGeometry.Handle == 0)
            throw new InvalidOperationException("Caption actions require the exact Gubb-drawn window on the selected host.");
        await RunThemeJourneyAsync(window, windows7, token);

        GubbTestCaptionButtonReceipt[] initialHits = await ReadCaptionHitsAsync(window, token);
        if (wayland && initialHits.Any(hit => hit.ExpectedHitCode != -1 || hit.ActualHitCode != -1))
            throw new InvalidOperationException("Wayland caption hits must not be represented as Win32 hit codes.");
        if (windows7)
        {
            GubbTestWindowGeometry restoredGeometry = await window.ReadGeometryAsync(token);
            ValidateHitGeometry(initialHits, restoredGeometry);
            ValidateWindows7Slots(initialHits);
            ValidateWindows7RestoredGeometry(initialHits);
            if (!wayland)
            {
                GubbTestCaptionBoundaryReceipt boundaries = await window.ReadGroupedCaptionBoundaryHitsAsync(token);
                ValidateWindows7Boundaries(boundaries, restoredGeometry);
                GubbTestCaptionMoveReceipt moved = await window.MoveGroupedCaptionWindowAsync(token);
                ValidateWindows7Move(moved, initialHits[0], restoredGeometry);
            }
        }

        GubbTestCaptionButtonActionReceipt cancelled = await window.CancelCaptionButtonDragAsync(
            GubbTestCaptionButton.Maximise, token);
        if (wayland && (cancelled.ExpectedHitCode != -1 || cancelled.ActualHitCode != -1))
            throw new InvalidOperationException("Wayland caption cancellation must not report Win32 hit codes.");
        if (cancelled.Button != GubbTestCaptionButton.Maximise || !cancelled.Cancelled ||
            cancelled.MaximisedBefore || cancelled.MaximisedAfter != false ||
            cancelled.ExpectedHitCode != cancelled.ActualHitCode || cancelled.AttemptedInputEvents != 2 ||
            cancelled.InsertedInputEvents != 2 || cancelled.WindowId != initialHits[0].WindowId ||
            cancelled.WindowHandle != initialHits[0].WindowHandle)
            throw new InvalidOperationException($"The Maximise drag-off action did not cancel with the expected input and initial-window identity (expected {initialHits[0].WindowId}/{initialHits[0].WindowHandle}, observed {cancelled.WindowId}/{cancelled.WindowHandle}; cancelled={cancelled.Cancelled}, before={cancelled.MaximisedBefore}, after={cancelled.MaximisedAfter}, expectedHit={cancelled.ExpectedHitCode}, actualHit={cancelled.ActualHitCode}, input={cancelled.AttemptedInputEvents}/{cancelled.InsertedInputEvents}).");

        GubbTestCaptionButtonActionReceipt maximised = await window.ToggleCaptionMaximiseAsync(token);
        if (wayland && (maximised.ExpectedHitCode != -1 || maximised.ActualHitCode != -1))
            throw new InvalidOperationException("Wayland Maximise must not report Win32 hit codes.");
        if (maximised.Button != GubbTestCaptionButton.Maximise || maximised.MaximisedBefore ||
            maximised.MaximisedAfter != true || maximised.Cancelled ||
            maximised.ExpectedHitCode != maximised.ActualHitCode || maximised.AttemptedInputEvents != 2 ||
            maximised.InsertedInputEvents != 2 || maximised.WindowId != initialHits[0].WindowId ||
            maximised.WindowHandle != initialHits[0].WindowHandle)
            throw new InvalidOperationException($"The Maximise action did not reach maximised state on the initial window (expected {initialHits[0].WindowId}/{initialHits[0].WindowHandle}, observed {maximised.WindowId}/{maximised.WindowHandle}; after={maximised.MaximisedAfter}, expectedHit={maximised.ExpectedHitCode}, actualHit={maximised.ActualHitCode}, input={maximised.AttemptedInputEvents}/{maximised.InsertedInputEvents}).");

        if (windows7)
        {
            GubbTestWindowGeometry maximisedGeometry = await window.ReadGeometryAsync(token);
            if (maximisedGeometry.Handle != maximised.WindowHandle || maximisedGeometry.Id != initialHits[0].WindowId ||
                maximisedGeometry.ContentWidth <= 0 || maximisedGeometry.ContentHeight <= 0)
                throw new InvalidOperationException($"Maximised geometry belonged to {maximisedGeometry.Id}/{maximisedGeometry.Handle}, expected {initialHits[0].WindowId}/{initialHits[0].WindowHandle}.");
            GubbTestCaptionButtonReceipt[] maximisedHits = await ReadCaptionHitsAsync(window, token);
            ValidateHitGeometry(maximisedHits, maximisedGeometry);
            ValidateWindows7Slots(maximisedHits);
            ValidateWindows7MaximisedGeometry(maximisedHits);
        }

        GubbTestCaptionButtonActionReceipt restored = await window.ToggleCaptionMaximiseAsync(token);
        if (wayland && (restored.ExpectedHitCode != -1 || restored.ActualHitCode != -1))
            throw new InvalidOperationException("Wayland Restore must not report Win32 hit codes.");
        if (restored.Button != GubbTestCaptionButton.Maximise || !restored.MaximisedBefore ||
            restored.MaximisedAfter != false || restored.Cancelled ||
            restored.ExpectedHitCode != restored.ActualHitCode || restored.AttemptedInputEvents != 2 ||
            restored.InsertedInputEvents != 2 || restored.WindowId != initialHits[0].WindowId ||
            restored.WindowHandle != initialHits[0].WindowHandle || restored.WindowHandle != maximised.WindowHandle)
            throw new InvalidOperationException($"The Restore action did not return the same window to its original state (expected {initialHits[0].WindowId}/{initialHits[0].WindowHandle}, observed {restored.WindowId}/{restored.WindowHandle}; before={restored.MaximisedBefore}, after={restored.MaximisedAfter}, expectedHit={restored.ExpectedHitCode}, actualHit={restored.ActualHitCode}, input={restored.AttemptedInputEvents}/{restored.InsertedInputEvents}).");

        GubbTestWindowGeometry beforeResize = await window.ReadGeometryAsync(token);
        double targetWidth = Math.Max(900, beforeResize.ContentWidth - 64);
        if (beforeResize.Handle != maximised.WindowHandle || targetWidth >= beforeResize.ContentWidth)
            throw new InvalidOperationException("The restored main window did not provide the required headroom for a 64-unit right-edge shrink.");
        GubbTestWindowGeometry resized = await window.ResizeRightEdgeAsync(targetWidth, token);
        GubbTestWindowGeometry afterResize = await window.ReadGeometryAsync(token);
        if (resized.Id != beforeResize.Id || resized.Handle != beforeResize.Handle ||
            afterResize.Id != beforeResize.Id || afterResize.Handle != beforeResize.Handle ||
            resized.Host != beforeResize.Host ||
            !(wayland
                ? resized.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal)
                : resized.Frame == "Gubb-drawn") ||
            resized.ContentWidth >= beforeResize.ContentWidth || Math.Abs(resized.ContentWidth - targetWidth) > 1 ||
            afterResize.ContentWidth >= beforeResize.ContentWidth ||
            Math.Abs(afterResize.ContentWidth - resized.ContentWidth) > 1 ||
            Math.Abs(afterResize.ContentHeight - beforeResize.ContentHeight) > 1 ||
            afterResize.Renderer != beforeResize.Renderer || afterResize.Scale != beforeResize.Scale)
            throw new InvalidOperationException($"The right-edge shrink changed identity/height or returned inconsistent geometry (before={beforeResize.Id}/{beforeResize.Handle} {beforeResize.ContentWidth}x{beforeResize.ContentHeight}, resized={resized.Id}/{resized.Handle} {resized.ContentWidth}x{resized.ContentHeight}, after={afterResize.Id}/{afterResize.Handle} {afterResize.ContentWidth}x{afterResize.ContentHeight}).");

        await window.ActivateCaptionCloseAsync(token);
    }

    internal static async Task RunHeldThemeAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);
        if (!(initial.Host == "Wayland"
                ? initial.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal)
                : initial.Frame == "Gubb-drawn") || initial.Host is not ("Win32" or "Wayland") ||
            initial.Host == "Win32" && initial.Handle == 0 || initial.Host == "Wayland" && initial.Handle != 0)
            throw new InvalidOperationException("The held-caption proof requires the exact Gubb-drawn main window.");
        if (initial.Host == "Wayland")
        {
            GubbTestWaylandCaptionThemeSwitchProofReceipt proof = await window.RunWaylandCaptionThemeSwitchProofAsync(token);
            if (proof.WindowId != initial.Id || proof.SurfaceId == 0 || proof.ButtonBeforeSwitch != 2 ||
                proof.ButtonAfterSwitch != 2 || proof.Windows7LayoutRevision <= proof.XpLayoutRevision ||
                proof.MaximisedAfterRelease || !proof.PressRetired ||
                proof.AttemptedInputEvents != 2 || proof.InsertedInputEvents != 2)
                throw new InvalidOperationException($"The held Wayland XP-to-Windows 7 caption proof was incomplete (window={proof.WindowId}/{proof.SurfaceId}, expected={initial.Id}, buttons={proof.ButtonBeforeSwitch}/{proof.ButtonAfterSwitch}, revisions={proof.XpLayoutRevision}/{proof.Windows7LayoutRevision}, maximised={proof.MaximisedAfterRelease}, retired={proof.PressRetired}, input={proof.AttemptedInputEvents}/{proof.InsertedInputEvents}).");
        }
        else
        {
            GubbTestCaptionThemeSwitchProofReceipt proof = await window.RunCaptionThemeSwitchProofAsync(token);
            if (proof.WindowId != initial.Id || proof.WindowHandle != initial.Handle ||
                proof.XpRightEdgeHitAfterSwitch != 20 || proof.StillMaximiseHitAtPressPoint != 9 ||
                proof.Windows7LayoutRevision <= proof.XpLayoutRevision || proof.MaximisedAfterRelease ||
                !proof.CaptureRetired || proof.AttemptedInputEvents != 2 || proof.InsertedInputEvents != 2)
                throw new InvalidOperationException($"The held XP-to-Windows 7 caption proof was incomplete (window={proof.WindowId}/{proof.WindowHandle}, expected={initial.Id}/{initial.Handle}, hits={proof.XpRightEdgeHitAfterSwitch}/{proof.StillMaximiseHitAtPressPoint}, revisions={proof.XpLayoutRevision}/{proof.Windows7LayoutRevision}, maximised={proof.MaximisedAfterRelease}, capture={proof.CaptureRetired}, input={proof.AttemptedInputEvents}/{proof.InsertedInputEvents}).");
        }
        await window.ById("combined-status").ExpectTextAsync(
            "Theme: Windows 7. Control values and selections are retained.", token);
        GubbTestWindowGeometry final = await window.ReadGeometryAsync(token);
        if (final.Id != initial.Id || final.Handle != initial.Handle || final.Revision <= initial.Revision ||
            final.ContentWidth != initial.ContentWidth || final.ContentHeight != initial.ContentHeight ||
            final.PixelWidth != initial.PixelWidth || final.PixelHeight != initial.PixelHeight)
            throw new InvalidOperationException("The held-caption theme switch did not retain the same unmaximised window geometry.");
        await window.ActivateCaptionCloseAsync(token);
    }

    private static void ValidateWindows7Move(GubbTestCaptionMoveReceipt moved,
        GubbTestCaptionButtonReceipt initialHit, GubbTestWindowGeometry initial)
    {
        if (moved.WindowId != initial.Id || moved.WindowHandle != initial.Handle ||
            moved.ClientWidth != initial.PixelWidth || moved.ClientHeight != initial.PixelHeight ||
            moved.Dpi != (uint)Math.Round(initial.Scale * 96) ||
            moved.InitialLeft == moved.FinalLeft || moved.InitialTop == moved.FinalTop ||
            moved.FinalLeft != moved.InitialLeft + moved.DeltaX ||
            moved.FinalTop != moved.InitialTop + moved.DeltaY ||
            moved.DeltaX != 24 || moved.DeltaY != 16 || moved.AttemptedInputEvents != 2 ||
            moved.InsertedInputEvents != 2 || moved.SafeTitleClientX < 0 || moved.SafeTitleClientY < 0 ||
            moved.SafeTitleClientX >= initial.PixelWidth || moved.SafeTitleClientY >= initial.PixelHeight)
            throw new InvalidOperationException($"The grouped caption move did not preserve the original window, extent and DPI or the fixed bounded delta (window={moved.WindowId}/{moved.WindowHandle}, expected={initial.Id}/{initial.Handle}, origin={moved.InitialLeft},{moved.InitialTop}->{moved.FinalLeft},{moved.FinalTop}, delta={moved.DeltaX},{moved.DeltaY}, extent={moved.ClientWidth}/{initialHit.ClientWidth}, dpi={moved.Dpi}, input={moved.AttemptedInputEvents}/{moved.InsertedInputEvents}).");
    }

    internal static async Task RunWindows7MinimiseAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await RunThemeJourneyAsync(window, windows7: true, token);

        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        GubbTestCaptionButtonReceipt[] hits = await ReadCaptionHitsAsync(window, token);
        ValidateHitGeometry(hits, geometry);
        ValidateWindows7Slots(hits);
        ValidateWindows7RestoredGeometry(hits);
        GubbTestCaptionMinimiseReceipt minimised = await window.MinimiseCaptionAsync(token);
        if (minimised.WindowId != geometry.Id || minimised.WindowHandle != geometry.Handle ||
            !minimised.IconicAfter || minimised.ExpectedHitCode != 8 || minimised.ActualHitCode != 8 ||
            minimised.AttemptedInputEvents != 2 || minimised.InsertedInputEvents != 2)
            throw new InvalidOperationException($"Windows 7 Minimise did not complete on the same original HWND with the expected input (expected {geometry.Id}/{geometry.Handle}, observed {minimised.WindowId}/{minimised.WindowHandle}, iconic={minimised.IconicAfter}, hit={minimised.ExpectedHitCode}/{minimised.ActualHitCode}, input={minimised.AttemptedInputEvents}/{minimised.InsertedInputEvents}).");
    }

    private static void ValidateWindows7Boundaries(GubbTestCaptionBoundaryReceipt receipt,
        GubbTestWindowGeometry geometry)
    {
        string[] names = ["minimise-maximise-left", "minimise-maximise-right", "maximise-close-left",
            "maximise-close-right", "safe-title-left-of-buttons", "client-side-of-right-resize", "right-resize-edge"];
        int[] codes = [8, 9, 9, 20, 2, 1, 11];
        if (receipt.WindowId != geometry.Id || receipt.WindowHandle != geometry.Handle ||
            receipt.Renderer != geometry.Renderer || Math.Abs(receipt.Scale - geometry.Scale) > 0.001 ||
            receipt.Dpi <= 0 || Math.Abs(receipt.Dpi / 96d - geometry.Scale) > 0.001 ||
            receipt.SurfaceWidth <= 0 || receipt.SurfaceHeight <= 0 || receipt.LayoutRevision < 0 ||
            Math.Abs(receipt.SurfaceWidth * receipt.Scale - geometry.PixelWidth) > 0.01 ||
            Math.Abs(receipt.SurfaceHeight * receipt.Scale - geometry.PixelHeight) > 0.01 ||
            geometry.PixelWidth <= 0 || geometry.PixelHeight <= 0 || geometry.ContentWidth <= 0 || geometry.ContentHeight <= 0 ||
            receipt.AttemptedInputEvents != 0 || receipt.InsertedInputEvents != 0 || receipt.Hits.Count != names.Length)
            throw new InvalidOperationException("The grouped Windows 7 boundary receipt did not match the positive committed client geometry, original window identity and zero-input scope.");
        for (int i = 0; i < names.Length; i++)
            if (receipt.Hits[i].Name != names[i] || receipt.Hits[i].ExpectedHitCode != codes[i] ||
                receipt.Hits[i].ActualHitCode != codes[i] || receipt.Hits[i].ClientX < 0 ||
                receipt.Hits[i].ClientX >= geometry.PixelWidth || receipt.Hits[i].ClientY < 0 ||
                receipt.Hits[i].ClientY >= geometry.PixelHeight)
                throw new InvalidOperationException($"Windows 7 grouped boundary {i} was {receipt.Hits[i].Name} {receipt.Hits[i].ExpectedHitCode}/{receipt.Hits[i].ActualHitCode}; expected {names[i]} {codes[i]}/{codes[i]}.");
    }

    private static async Task RunThemeJourneyAsync(GubbTestWindow window, bool windows7, CancellationToken token)
    {
        if (windows7)
            await window.ById("combined-status").ExpectTextAsync(
                "Ready. Choose a control to interact with its live preview.", token);
        await window.ById("combined-theme-readout").ExpectTextAsync("Theme: Gubb Dark", token);
        await CombinedGalleryCase.SelectThemeAsync(window, "Windows XP Blue", 1, 2, token);
        if (windows7)
            await CombinedGalleryCase.SelectThemeAsync(window, "Windows 7", 2, 3, token);
    }

    private static void ValidateHitGeometry(GubbTestCaptionButtonReceipt[] hits, GubbTestWindowGeometry geometry)
    {
        if (hits.Any(hit => hit.WindowId != geometry.Id || hit.WindowHandle != geometry.Handle ||
            hit.ClientWidth != geometry.PixelWidth || hit.ClientHeight != geometry.PixelHeight ||
            Math.Abs(hit.Scale - geometry.Scale) > 0.001))
            throw new InvalidOperationException("Caption hit properties did not match the same window's committed geometry and physical client extent.");
    }

    private static async Task<GubbTestCaptionButtonReceipt[]> ReadCaptionHitsAsync(GubbTestWindow window, CancellationToken token)
    {
        var hits = new List<GubbTestCaptionButtonReceipt>();
        foreach (GubbTestCaptionButton button in Enum.GetValues<GubbTestCaptionButton>())
        {
            GubbTestCaptionButtonReceipt hit = await window.ReadCaptionButtonHitAsync(button, token);
            if (hit.Button != button || hit.ExpectedHitCode != hit.ActualHitCode ||
                hit.ClientX < 0 || hit.ClientX >= hit.ClientWidth || hit.ClientY < 0 || hit.ClientY >= hit.ClientHeight ||
                hit.AttemptedInputEvents != 0 || hit.InsertedInputEvents != 0 ||
                hits.Count > 0 && (hit.WindowId != hits[0].WindowId || hit.WindowHandle != hits[0].WindowHandle))
                throw new InvalidOperationException($"The {button} caption hit did not produce a valid scoped zero-input receipt for the same window.");
            hits.Add(hit);
        }
        return hits.ToArray();
    }

    private static void ValidateWindows7Slots(GubbTestCaptionButtonReceipt[] hits)
    {
        double[] expectedWidths = [26, 24, 43];
        for (int i = 0; i < hits.Length; i++)
        {
            if (Math.Abs(hits[i].Width - expectedWidths[i]) > 0.01 ||
                (i > 0 && Math.Abs(hits[i].Left - (hits[i - 1].Left + hits[i - 1].Width)) > 0.01))
                throw new InvalidOperationException($"Windows 7 caption slot {hits[i].Button} had unexpected width or adjacency (left={hits[i].Left}, width={hits[i].Width}, expectedWidth={expectedWidths[i]}, previousRight={(i == 0 ? 0 : hits[i - 1].Left + hits[i - 1].Width)}).");
        }
    }

    private static void ValidateWindows7RestoredGeometry(GubbTestCaptionButtonReceipt[] hits)
    {
        foreach (GubbTestCaptionButtonReceipt hit in hits)
        {
            if (Math.Abs(hit.Top) > 0.01 || Math.Abs(hit.Height - 19) > 0.01)
                throw new InvalidOperationException($"Restored Windows 7 {hit.Button} slot geometry was top={hit.Top}, height={hit.Height}; expected top=0, height=19.");
        }
        GubbTestCaptionButtonReceipt close = hits.Single(hit => hit.Button == GubbTestCaptionButton.Close);
        double logicalSurfaceWidth = close.ClientWidth / close.Scale;
        double rightInset = logicalSurfaceWidth - (close.Left + close.Width);
        if (rightInset <= 0 || rightInset >= close.Width)
            throw new InvalidOperationException($"Restored Windows 7 Close slot had an implausible right inset: surface={logicalSurfaceWidth}, left={close.Left}, width={close.Width}, inset={rightInset}.");
    }

    private static void ValidateWindows7MaximisedGeometry(GubbTestCaptionButtonReceipt[] hits)
    {
        foreach (GubbTestCaptionButtonReceipt hit in hits)
        {
            if (Math.Abs(hit.Top) > 0.01 || Math.Abs(hit.Height - 19) > 0.01)
                throw new InvalidOperationException($"Maximised Windows 7 {hit.Button} slot geometry was top={hit.Top}, height={hit.Height}; expected top=0, height=19.");
        }
        GubbTestCaptionButtonReceipt close = hits.Single(hit => hit.Button == GubbTestCaptionButton.Close);
        double logicalSurfaceWidth = close.ClientWidth / close.Scale;
        double inset = logicalSurfaceWidth - (close.Left + close.Width);
        if (Math.Abs(inset) > 0.01)
            throw new InvalidOperationException($"Maximised Windows 7 Close did not meet the logical surface right edge (surface={logicalSurfaceWidth}, left={close.Left}, width={close.Width}, inset={inset}).");
    }
}
