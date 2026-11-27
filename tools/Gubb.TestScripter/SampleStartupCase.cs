using Gubb.Testing;

internal static class SampleStartupCase
{
    internal static async Task<GubbTestReceipt> RunWin32Async(string executable, string[] arguments, CancellationToken token)
    {
        GubbTestWindowGeometry? initial = null;
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            initial = await RunAsync(app, caseToken);
        }, new GubbTestOptions { Arguments = arguments }, token);
        if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32" } window ||
            initial is not { } geometry || window.Id != geometry.Id || window.Handle != geometry.Handle ||
            receipt.ChildProcessId != geometry.ProcessId || receipt.ChildExitCode != 0 ||
            !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination ||
            receipt.CleanupErrors.Count != 0)
            throw ReceiptFailure("The standalone sample receipt did not prove a stable Win32 startup window and clean normal close.", receipt);
        return receipt;
    }

    internal static async Task<GubbTestReceipt> RunWslgAsync(GubbTestWslgTarget target, string[] arguments, CancellationToken token)
    {
        GubbTestReceipt receipt = await GubbTest.RunAsync(target, async (_, caseToken) =>
            await Task.Delay(TimeSpan.FromSeconds(1), caseToken), new GubbTestOptions { Arguments = arguments }, token);
        if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Wayland" or "WSLg" } window ||
            window.Handle != 0 || !double.IsFinite(window.Scale) || window.Scale <= 0 ||
            !double.IsFinite(window.ContentWidth) || !double.IsFinite(window.ContentHeight) ||
            window.ContentWidth <= 0 || window.ContentHeight <= 0 || window.PixelWidth <= 0 || window.PixelHeight <= 0 ||
            receipt.ChildProcessId is not > 0 || receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
            receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0 || receipt.Steps.Count != 0 ||
            receipt.Wslg is not { ProjectionOwnerProcessId: > 0, SurfaceId: > 0, ConfigureGeneration: > 0, SurfaceWidth: > 0, SurfaceHeight: > 0,
                BufferScale: > 0, TransportExitCode: 0, LinuxChildStatus: "Exited", Calibration: { Count: 0 } } wayland ||
            wayland.ProjectedWindowHandle is not > 0 || wayland.WindowMarker.Length == 0)
            throw ReceiptFailure("The WSLg startup and normal-close receipt omitted positive committed window/surface geometry or a clean projected close.", receipt);
        return receipt;
    }

    internal static async Task<GubbTestWindowGeometry> RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindowGeometry first = await app.MainWindow.ReadGeometryAsync(token);
        await Task.Delay(TimeSpan.FromSeconds(1), token);
        GubbTestWindowGeometry second = await app.MainWindow.ReadGeometryAsync(token);
        if (first.Host != "Win32" || first.Handle == 0 || first.ProcessId == 0 ||
            first.Frame is not ("native" or "Gubb-drawn" or "frameless") ||
            first.Renderer is not ("GDI" or "Vulkan") || !double.IsFinite(first.Scale) || first.Scale <= 0 ||
            !double.IsFinite(first.ContentWidth) || !double.IsFinite(first.ContentHeight) ||
            first.ContentWidth <= 0 || first.ContentHeight <= 0 || first.PixelWidth <= 0 || first.PixelHeight <= 0)
            throw new InvalidOperationException("The standalone sample did not publish positive Win32 committed geometry.");

        if (second.Id != first.Id || second.Handle != first.Handle || second.ProcessId != first.ProcessId ||
            second.Host != first.Host || second.Renderer != first.Renderer || second.Frame != first.Frame ||
            !double.IsFinite(second.Scale) || second.Scale <= 0 ||
            !double.IsFinite(second.ContentWidth) || !double.IsFinite(second.ContentHeight) ||
            second.ContentWidth <= 0 || second.ContentHeight <= 0 || second.PixelWidth <= 0 || second.PixelHeight <= 0)
            throw new InvalidOperationException("The standalone sample's window identity or committed geometry changed between consecutive reads.");

        return first;
    }

    private static InvalidDataException ReceiptFailure(string message, GubbTestReceipt receipt)
    {
        var error = new InvalidDataException(message);
        error.Data["Gubb.Testing.Receipt"] = receipt;
        return error;
    }
}
