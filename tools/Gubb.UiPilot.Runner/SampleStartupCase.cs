using Gubb.UiPilot;

internal static class SampleStartupCase
{
    internal static async Task<GubbTestReceipt> RunAsync(string executable, string[] arguments, string expectedHost,
        CancellationToken token)
    {
        GubbTestWindowGeometry? initial = null;
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            initial = await RunAsync(app, expectedHost, caseToken);
        }, new GubbTestOptions { Arguments = arguments }, token);

        if (receipt.Outcome != "passed" || receipt.Window is not { } window || initial is not { } geometry ||
            window.Host != expectedHost || window.Id != geometry.Id || window.Handle != geometry.Handle ||
            receipt.ChildProcessId != geometry.ProcessId || receipt.ChildExitCode != 0 ||
            !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination ||
            receipt.CleanupErrors.Count != 0)
            throw ReceiptFailure("The standalone sample receipt did not prove stable window geometry and clean normal close.", receipt);

        if (expectedHost == "Win32")
        {
            if (window.Handle == 0 || geometry.Frame is not ("native" or "Gubb-drawn" or "frameless") ||
                geometry.Renderer is not ("GDI" or "Vulkan"))
                throw ReceiptFailure("The standalone Win32 sample did not retain its exact window, frame and renderer identity.", receipt);
        }
        else if (expectedHost == "Wayland")
        {
            if (window.Handle != 0 || window.Renderer != "Vulkan" || geometry.Renderer != "Vulkan" ||
                !double.IsFinite(window.Scale) || window.Scale <= 0 ||
                !double.IsFinite(window.ContentWidth) || !double.IsFinite(window.ContentHeight) ||
                window.ContentWidth <= 0 || window.ContentHeight <= 0 || window.PixelWidth <= 0 ||
                window.PixelHeight <= 0 || string.IsNullOrWhiteSpace(geometry.Frame) ||
                receipt.Steps.Count != 2 || receipt.Steps.Any(step => step.Action != "read main window geometry" ||
                    step.Phase != "complete" || step.AttemptedInputEvents != 0 || step.InsertedInputEvents != 0))
                throw ReceiptFailure("The standalone Wayland sample did not prove two observation-only Vulkan geometry reads and normal close.", receipt);
        }
        else if (expectedHost == "X11")
        {
            if (window.Handle != 0 || window.Renderer is not ("Software" or "OpenGL" or "Vulkan") ||
                geometry.Renderer != window.Renderer || !double.IsFinite(window.Scale) || window.Scale <= 0 ||
                !double.IsFinite(window.ContentWidth) || !double.IsFinite(window.ContentHeight) ||
                window.ContentWidth <= 0 || window.ContentHeight <= 0 || window.PixelWidth <= 0 ||
                window.PixelHeight <= 0 || string.IsNullOrWhiteSpace(geometry.Frame) ||
                receipt.X11Window is not { WindowId: > 0, KeyboardFocused: true,
                    DisplayWidth: > 0, DisplayHeight: > 0 } x11 ||
                x11.WindowWidth != window.PixelWidth || x11.WindowHeight != window.PixelHeight ||
                receipt.Steps.Count != 2 || receipt.Steps.Any(step => step.Action != "read main window geometry" ||
                    step.Phase != "complete" || step.AttemptedInputEvents != 0 || step.InsertedInputEvents != 0))
                throw ReceiptFailure("The standalone X11 sample did not prove two observation-only geometry reads, an authenticated XID and normal close.", receipt);
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(expectedHost));
        }

        return receipt;
    }

    internal static async Task<GubbTestWindowGeometry> RunAsync(GubbTestApp app, string expectedHost,
        CancellationToken token)
    {
        GubbTestWindowGeometry first = await app.MainWindow.ReadGeometryAsync(token);
        await Task.Delay(TimeSpan.FromSeconds(1), token);
        GubbTestWindowGeometry second = await app.MainWindow.ReadGeometryAsync(token);

        RequirePositiveGeometry(first, expectedHost);
        RequirePositiveGeometry(second, expectedHost);
        bool identityChanged = second.Id != first.Id || second.Handle != first.Handle ||
            second.ProcessId != first.ProcessId || second.Host != first.Host;
        bool win32LabelsChanged = expectedHost == "Win32" &&
            (second.Renderer != first.Renderer || second.Frame != first.Frame);
        bool waylandRendererChanged = expectedHost == "Wayland" &&
            (first.Renderer != "Vulkan" || second.Renderer != "Vulkan");
        bool x11RendererChanged = expectedHost == "X11" &&
            (first.Handle != 0 || first.Renderer is not ("Software" or "OpenGL" or "Vulkan") ||
                second.Renderer != first.Renderer);
        if (identityChanged || win32LabelsChanged || waylandRendererChanged || x11RendererChanged)
            throw new InvalidOperationException("The standalone sample's window identity or committed geometry changed between consecutive reads.");

        return first;
    }

    private static void RequirePositiveGeometry(GubbTestWindowGeometry geometry, string expectedHost)
    {
        if (geometry.Host != expectedHost || !double.IsFinite(geometry.Scale) || geometry.Scale <= 0 ||
            !double.IsFinite(geometry.ContentWidth) || !double.IsFinite(geometry.ContentHeight) ||
            geometry.ContentWidth <= 0 || geometry.ContentHeight <= 0 || geometry.PixelWidth <= 0 ||
            geometry.PixelHeight <= 0 || geometry.ProcessId == 0)
            throw new InvalidOperationException($"The standalone {expectedHost} sample did not publish positive committed geometry.");
    }

    private static InvalidDataException ReceiptFailure(string message, GubbTestReceipt receipt)
    {
        var error = new InvalidDataException(message);
        GubbTest.AttachReceipt(error, receipt);
        return error;
    }
}
