using Gubb.Testing;

internal static class CombinedThemesWaylandCase
{
    private static readonly string[] ThemeStatuses =
    [
        "Theme: WinForms Dark. Values, focus and editor undo history are retained.",
        "Theme: Windows XP Blue. Values, focus and editor undo history are retained.",
        "Theme: Windows 7. Values, focus and editor undo history are retained."
    ];

    internal static async Task<GubbTestReceipt> RunAsync(GubbTestWslgTarget target, CancellationToken token)
    {
        GubbTestReceipt receipt = await GubbTest.RunAsync(target, ExerciseAsync,
            new GubbTestOptions { Arguments = ["--combined-themes", "--message-box-test-proof"] }, token);
        try { VerifyReceipt(receipt); }
        catch (Exception error)
        {
            error.Data["Gubb.Testing.Receipt"] = receipt;
            throw;
        }
        return receipt;
    }

    private static async Task ExerciseAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await window.ById("combined-status").ExpectTextAsync(
            "Theme: WinForms Light. OS appearance reports are informational until Follow OS is selected. Type, move controls, scroll, then switch with F6.", token);

        foreach (string status in ThemeStatuses)
        {
            await window.ById("theme-switch-button").ClickAsync(token);
            await window.ById("combined-status").ExpectTextAsync(status, token);
        }
    }

    internal static void VerifyReceipt(GubbTestReceipt receipt)
    {
        if (receipt is not
            {
                Outcome: "passed",
                ChildExitCode: 0,
                CloseRequested: true,
                ForcedTermination: false,
                CleanupErrors.Count: 0,
                Window: { Host: "Wayland" or "WSLg", Renderer: "Vulkan", Frame: "Gubb-drawn", Handle: 0 } window,
                Wslg: { ProjectedWindowHandle: > 0, ProjectionOwnerProcessId: > 0, ProjectionClientWidth: > 0,
                    ProjectionClientHeight: > 0, SurfaceId: > 0, ConfigureGeneration: > 0, SurfaceWidth: > 0,
                    SurfaceHeight: > 0, BufferScale: > 0, LinuxChildStatus: "Exited", TransportExitCode: 0 } wslg })
            throw new InvalidDataException("The Combined Themes WSLg run did not report a clean close of a Gubb-drawn Vulkan Wayland window with a qualified projection and surface.");

        if (window.Scale <= 0 || window.ContentWidth <= 0 || window.ContentHeight <= 0 || window.PixelWidth <= 0 || window.PixelHeight <= 0 ||
            (long)wslg.SurfaceWidth!.Value * wslg.BufferScale!.Value != window.PixelWidth ||
            (long)wslg.SurfaceHeight!.Value * wslg.BufferScale!.Value != window.PixelHeight ||
            window.Scale != wslg.BufferScale ||
            wslg.Calibration.Count < 3)
            throw new InvalidDataException("The WSLg receipt did not contain positive logical/native extents and calibrated surface dimensions matching the reported buffer scale.");

        foreach (GubbTestWslgProbe probe in wslg.Calibration)
            if (probe.Motion.SurfaceId != wslg.SurfaceId || probe.Motion.ConfigureGeneration <= 0)
                throw new InvalidDataException("WSLg calibration evidence did not belong to the receipt's bound surface and a positive configure generation.");

        GubbTestStep[] clicks = receipt.Steps.Where(step => step.Action == "click" && step.Locator == "theme-switch-button").ToArray();
        if (clicks.Length != ThemeStatuses.Length || clicks.Any(step => step is not
            { Phase: "complete", AttemptedInputEvents: 2, InsertedInputEvents: 2,
                WaylandInput: { Status: "confirmed", Events.Count: 2 } input } ||
                input.Events.Any(item => item.SurfaceId != wslg.SurfaceId || item.ConfigureGeneration <= 0 || item.Code != 0x110) ||
                input.Events[0].ConfigureGeneration != input.Events[1].ConfigureGeneration ||
                input.Events[0].Down != true || input.Events[1].Down != false))
            throw new InvalidDataException("The three theme changes did not each have confirmed down/up receipts on the same Wayland surface and generation per click.");
    }
}
