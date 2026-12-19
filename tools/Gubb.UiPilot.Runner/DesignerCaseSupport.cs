using Gubb.UiPilot;

internal static class DesignerCaseSupport
{
    internal static string ExpectedHost => OperatingSystem.IsLinux() ? "Wayland" : "Win32";

    internal static bool IsDesignerExecutable(string path)
    {
        string expectedName = OperatingSystem.IsWindows() ? "Gubb.Designer.exe" : "Gubb.Designer";
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFileName(path), expectedName, comparison);
    }

    internal static bool IsExpectedHost(string host) =>
        string.Equals(host, ExpectedHost, StringComparison.Ordinal);

    internal static bool HasExpectedHandle(Gubb.UiPilot.GubbTestWindowGeometry geometry) =>
        ExpectedHost == "Wayland" ? geometry.Handle == 0 : geometry.Handle != 0;

    internal static void RequireWaylandCompletion(Gubb.UiPilot.GubbTestReceipt receipt, bool requireNoInput)
    {
        if (receipt.Outcome != "passed" || receipt.Window is not { } window)
            throw WaylandCompletionFailure(receipt);

        if (window.Host != "Wayland" || window.Handle != 0 || string.IsNullOrWhiteSpace(window.Id) ||
            window.Renderer != "Vulkan" || string.IsNullOrWhiteSpace(window.Frame))
            throw WaylandCompletionFailure(receipt);

        if (!double.IsFinite(window.Scale) || window.Scale <= 0 ||
            !double.IsFinite(window.ContentWidth) || window.ContentWidth <= 0 ||
            !double.IsFinite(window.ContentHeight) || window.ContentHeight <= 0 ||
            window.PixelWidth <= 0 || window.PixelHeight <= 0)
            throw WaylandCompletionFailure(receipt);

        if (receipt.ChildProcessId <= 0 || receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
            receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
            throw WaylandCompletionFailure(receipt);

        if (requireNoInput && receipt.Steps.Any(step => step.AttemptedInputEvents != 0 || step.InsertedInputEvents != 0))
            throw WaylandCompletionFailure(receipt);
    }

    private static InvalidDataException WaylandCompletionFailure(Gubb.UiPilot.GubbTestReceipt receipt)
    {
        var error = new InvalidDataException("The Linux Designer case did not retain its Wayland/Vulkan window through positive committed geometry and normal owned-process close.");
        GubbTest.AttachReceipt(error, receipt);
        return error;
    }
}
