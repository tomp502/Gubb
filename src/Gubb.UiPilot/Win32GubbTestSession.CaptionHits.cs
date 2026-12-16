using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    protected override async Task<GubbTestCaptionBoundaryReceipt> ReadGroupedCaptionBoundaryHitsCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        if (WindowInfo is not { Host: "Win32", Frame: "Gubb-drawn" } info || _initialWindow is not { } initial ||
            info.Id != initial.Id || info.Handle != initial.Handle || WindowHandle != (nint)initial.Handle)
            throw new InvalidOperationException("Grouped caption boundary checks require the exact ordinary Win32 Gubb-drawn main window.");

        async Task<(TestingWindow Window, TestingWin32CaptionButtonState State)> Read(
            GubbTestCaptionButton button)
        {
            TestingObservation observation = await ObserveCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
            TestingWin32CaptionButtonState state = RequireCaptionState(observation, button);
            if (observation.Window is not { } window || window.Id != info.Id || window.Handle != info.Handle ||
                window.Host != "Win32" || window.Frame != "Gubb-drawn" || window.InputBlocked)
                throw new InvalidOperationException("The caption boundary observation does not belong to the current unblocked main window.");
            return (window, state);
        }

        Update(attempt, step => step with { Phase = "observe committed grouped caption slots" });
        var firstMinimise = await Read(GubbTestCaptionButton.Minimise).ConfigureAwait(false);
        var firstMaximise = await Read(GubbTestCaptionButton.Maximise).ConfigureAwait(false);
        var firstClose = await Read(GubbTestCaptionButton.Close).ConfigureAwait(false);
        if (!SameDataGridWindow(firstMinimise.Window, firstMaximise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, firstClose.Window))
            throw new InvalidOperationException("The grouped caption slots were observed on different main-window revisions.");
        Win32TestDesktop.WindowGeometry targetWindow = Win32TestDesktop.ReadWindowGeometry(
            checked((nint)info.Handle), processId);
        if (targetWindow.ClientWidth != firstMinimise.Window.PixelWidth ||
            targetWindow.ClientHeight != firstMinimise.Window.PixelHeight ||
            targetWindow.Dpi / 96d != firstMinimise.Window.Scale)
            throw new InvalidOperationException("The grouped caption observation differs from the exact HWND client rectangle or DPI.");
        Win32TestDesktop.CaptionBoundaryTarget[] targets = Win32TestDesktop.GetGroupedCaptionBoundaryTargets(
            firstMinimise.Window, processId, firstMinimise.State, firstMaximise.State, firstClose.State).ToArray();

        Update(attempt, step => step with { Phase = "recheck grouped caption slots before bounded native hit tests" });
        var currentMinimise = await Read(GubbTestCaptionButton.Minimise).ConfigureAwait(false);
        var currentMaximise = await Read(GubbTestCaptionButton.Maximise).ConfigureAwait(false);
        var currentClose = await Read(GubbTestCaptionButton.Close).ConfigureAwait(false);
        if (!SameDataGridWindow(firstMinimise.Window, currentMinimise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, currentMaximise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, currentClose.Window) ||
            currentMinimise.State != firstMinimise.State || currentMaximise.State != firstMaximise.State ||
            currentClose.State != firstClose.State ||
            Win32TestDesktop.ReadWindowGeometry(checked((nint)info.Handle), processId) != targetWindow ||
            TargetWindow(null) != (nint)info.Handle)
            throw new InvalidOperationException("The committed grouped caption geometry or exact HWND changed before WM_NCHITTEST.");
        Win32TestDesktop.CaptionBoundaryTarget[] currentTargets = Win32TestDesktop.GetGroupedCaptionBoundaryTargets(
            currentMinimise.Window, processId, currentMinimise.State, currentMaximise.State, currentClose.State).ToArray();
        if (!currentTargets.SequenceEqual(targets))
            throw new InvalidOperationException("The integer caption boundary points changed before WM_NCHITTEST.");

        var hits = new TestingWin32CaptionBoundaryHit[targets.Length];
        nint target = checked((nint)info.Handle);
        for (int i = 0; i < targets.Length; i++)
        {
            Win32TestDesktop.CaptionBoundaryTarget hit = targets[i];
            Update(attempt, step => step with { Phase = $"bounded WM_NCHITTEST: {hit.Point.Name}" });
            int actual = Win32TestDesktop.VerifyCaptionRegionHit(target, processId, hit.Screen,
                hit.Point.ExpectedHitCode);
            hits[i] = new(hit.Point.Name, hit.Point.ClientX, hit.Point.ClientY,
                hit.Point.ExpectedHitCode, actual);
        }

        var afterMinimise = await Read(GubbTestCaptionButton.Minimise).ConfigureAwait(false);
        var afterMaximise = await Read(GubbTestCaptionButton.Maximise).ConfigureAwait(false);
        var afterClose = await Read(GubbTestCaptionButton.Close).ConfigureAwait(false);
        if (!SameDataGridWindow(firstMinimise.Window, afterMinimise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, afterMaximise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, afterClose.Window) ||
            afterMinimise.State != firstMinimise.State || afterMaximise.State != firstMaximise.State ||
            afterClose.State != firstClose.State ||
            Win32TestDesktop.ReadWindowGeometry(target, processId) != targetWindow || TargetWindow(null) != target)
            throw new InvalidOperationException("The read-only grouped caption boundary checks changed or outlived the committed exact HWND geometry.");
        if (attempt.Step.AttemptedInputEvents != 0 || attempt.Step.InsertedInputEvents != 0)
            throw new InvalidOperationException("A read-only caption boundary check unexpectedly inserted native input.");

        Update(attempt, step => step with { Phase = "complete", Status = "grouped-caption-boundaries-verified" });
        return new(info.Id, info.Handle, firstMinimise.Window.Renderer, checked((int)targetWindow.Dpi),
            firstMinimise.State.Scale, firstMinimise.State.SurfaceWidth, firstMinimise.State.SurfaceHeight,
            firstMinimise.State.Border, firstMinimise.State.TitleHeight, firstMinimise.State.LayoutRevision,
            hits, 0, 0);
    }

    protected override async Task<GubbTestCaptionButtonReceipt> ReadCaptionButtonHitCoreAsync(
        GubbTestCaptionButton button, ActionAttempt attempt, CancellationToken token)
    {
        CaptionButtonAdmission admission = await PrepareCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "complete", Status = "caption-edge-verified" });
        return new GubbTestCaptionButtonReceipt(admission.Info.Id, admission.Info.Handle, button,
            admission.Caption.Left, admission.Caption.Top, admission.Caption.Width, admission.Caption.Height, admission.Caption.Scale,
            admission.Target.Client.X, admission.Target.Client.Y, admission.Target.Screen.X, admission.Target.Screen.Y,
            admission.Target.Dpi, admission.Target.ClientWidth, admission.Target.ClientHeight,
            admission.ExpectedHitCode, admission.ActualHitCode, 0, 0);
    }

    private async Task<CaptionButtonAdmission> PrepareCaptionButtonAsync(GubbTestCaptionButton button,
        ActionAttempt attempt, CancellationToken token, bool requireThemeSwitchProofArmed = false)
    {
        if (button is not (GubbTestCaptionButton.Minimise or GubbTestCaptionButton.Maximise or GubbTestCaptionButton.Close))
            throw new ArgumentOutOfRangeException(nameof(button));
        if (WindowInfo is not { Host: "Win32", Frame: "Gubb-drawn" } info || _initialWindow is not { } initial ||
            info.Id != initial.Id || info.Handle != initial.Handle || WindowHandle != (nint)initial.Handle)
            throw new InvalidOperationException("Caption hit checks require the exact ordinary Win32 Gubb-drawn main window.");

        nint targetWindow = TargetWindow(null);
        if (targetWindow != (nint)info.Handle)
            throw new InvalidOperationException("The caption target HWND changed before the read-only hit check.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with { Phase = "observe exact Gubb-drawn caption geometry" });
        TestingObservation first = await ObserveCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
        TestingWin32CaptionButtonState caption = RequireCaptionState(first, button);
        if (requireThemeSwitchProofArmed && !caption.CaptionThemeSwitchProofArmed)
            throw new InvalidOperationException("The held-caption proof is not armed by this exact opted-in XP Blue fixture.");
        if (first.Window is not { } firstWindow || first.Window.Id != info.Id || first.Window.Handle != info.Handle ||
            firstWindow.Host != "Win32" || firstWindow.Frame != "Gubb-drawn" || firstWindow.InputBlocked)
            throw new InvalidOperationException("The caption observation does not belong to the current active Gubb-drawn main window.");

        Win32TestDesktop.WindowGeometry nativeBefore = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
        if (nativeBefore.ClientWidth != firstWindow.PixelWidth || nativeBefore.ClientHeight != firstWindow.PixelHeight ||
            nativeBefore.Dpi / 96d != firstWindow.Scale)
            throw new InvalidOperationException("The projected caption client extent or DPI differs from the exact HWND.");
        Win32TestDesktop.CaptionButtonTarget target = Win32TestDesktop.GetCaptionButtonEdgeTarget(firstWindow,
            processId, caption);
        int expectedHit = caption.ExpectedHitCode;

        Update(attempt, step => step with { Phase = "recheck exact caption state before native hit test" });
        TestingObservation current = await ObserveCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
        TestingWin32CaptionButtonState currentCaption = RequireCaptionState(current, button);
        if (current.Window is not { } currentWindow || !SameDataGridWindow(firstWindow, currentWindow) ||
            current.Window.InputBlocked || currentCaption != caption ||
            Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != nativeBefore ||
            TargetWindow(null) != targetWindow)
            throw new InvalidOperationException("The exact caption geometry, window, client extent or DPI changed before WM_NCHITTEST.");
        Win32TestDesktop.CaptionButtonTarget currentTarget = Win32TestDesktop.GetCaptionButtonEdgeTarget(currentWindow,
            processId, currentCaption);
        if (currentTarget != target)
            throw new InvalidOperationException("The exact physical caption edge changed before WM_NCHITTEST.");

        Update(attempt, step => step with { Phase = "verify physical caption edge with bounded WM_NCHITTEST" });
        int actualHit = Win32TestDesktop.VerifyCaptionButtonHit(targetWindow, processId, target.Screen, expectedHit);
        TestingObservation after = await ObserveCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
        TestingWin32CaptionButtonState afterCaption = RequireCaptionState(after, button);
        if (after.Window is not { } afterWindow || !SameDataGridWindow(firstWindow, afterWindow) ||
            afterWindow.InputBlocked || afterCaption != caption ||
            Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != nativeBefore ||
            TargetWindow(null) != targetWindow)
            throw new InvalidOperationException("The read-only caption hit check changed or outlived the exact target window geometry.");

        return new CaptionButtonAdmission(info, firstWindow, caption, nativeBefore, target, expectedHit, actualHit);
    }

    private async Task<TestingObservation> ObserveCaptionButtonAsync(GubbTestCaptionButton button,
        ActionAttempt attempt, CancellationToken token, bool allowNotReady = false)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest
        {
            Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
            Win32CaptionButton = (int)button
        }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.Status != "ok" && !(allowNotReady && observation.Status == "not-ready"))
            throw new InvalidOperationException($"The exact caption button observation returned '{CleanNullable(observation.Status)}'. {CleanNullable(observation.Detail)}");
        if (observation.Status == "ok" &&
            observation.Win32CaptionButtonProtocol != TestingProtocol.Win32CaptionButtonProtocolName)
            throw new NotSupportedException("The application host does not support private Win32 caption hit protocol 'gubb-win32-caption-button-v1'.");
        return observation;
    }

    private static TestingWin32CaptionButtonState RequireCaptionState(TestingObservation observation,
        GubbTestCaptionButton button)
    {
        if (observation.Win32CaptionButton is not { } caption || caption.Button != (int)button ||
            caption.LayoutRevision < 0 || caption.Scale <= 0 || !double.IsFinite(caption.Scale) ||
            !double.IsFinite(caption.Left) || !double.IsFinite(caption.Top) ||
            !double.IsFinite(caption.Width) || caption.Width <= 0 ||
            !double.IsFinite(caption.Height) || caption.Height <= 0)
            throw new InvalidDataException("The caption hit observation returned malformed button geometry or identity.");
        return caption;
    }

    private sealed record CaptionButtonAdmission(GubbTestWindowInfo Info, TestingWindow Window,
        TestingWin32CaptionButtonState Caption, Win32TestDesktop.WindowGeometry NativeGeometry,
        Win32TestDesktop.CaptionButtonTarget Target, int ExpectedHitCode, int ActualHitCode);
}
