using Gubb.UiPilot;

internal static class ToolWindowCaptionCase
{
    internal static async Task RunAsync(GubbTestApp app, string theme, string renderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        bool wayland = geometry.Host == "Wayland";
        if ((!wayland && (geometry.Host != "Win32" || geometry.Handle == 0)) ||
            (wayland && geometry.Handle != 0) ||
            !(wayland
                ? geometry.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal)
                : geometry.Frame == "Gubb-drawn") || geometry.Renderer != renderer ||
            Math.Abs(geometry.ContentWidth - 272) > 1 ||
            Math.Abs(geometry.ContentHeight - 128) > 1)
            throw new InvalidOperationException($"The owned palette did not expose the exact compact {renderer} Gubb-drawn geometry (host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}, size={geometry.ContentWidth}x{geometry.ContentHeight}).");

        GubbTestCaptionButtonReceipt close = await window.ReadCaptionButtonHitAsync(GubbTestCaptionButton.Close, token);
        double expectedWidth = theme == "windows7" ? 43 : 32;
        double expectedTop = theme == "windows7" ? 0 : Math.Round(4 * close.Scale) / close.Scale;
        double expectedHeight = theme == "windows7" ? 19 : Math.Round(24 * close.Scale) / close.Scale - expectedTop;
        int expectedHit = wayland ? -1 : 20;
        if (theme is not ("windows7" or "xp-blue") || close.Scale <= 0 || close.WindowId != geometry.Id || close.WindowHandle != geometry.Handle ||
            close.ExpectedHitCode != expectedHit || close.ActualHitCode != expectedHit || Math.Abs(close.Width - expectedWidth) > 0.01 ||
            Math.Abs(close.Top - expectedTop) > 0.01 || Math.Abs(close.Height - expectedHeight) > 0.01 || close.ClientX < 0 || close.ClientY < 0 ||
            close.ClientX >= close.ClientWidth || close.ClientY >= close.ClientHeight ||
            close.ExpectedHitCode != close.ActualHitCode || close.AttemptedInputEvents != 0 ||
            close.InsertedInputEvents != 0 || close.ClientWidth != geometry.PixelWidth ||
            close.ClientHeight != geometry.PixelHeight || close.Width <= 0 || close.Height <= 0)
            throw new InvalidOperationException("The owned palette Close-only caption hit was not a scoped zero-input match for the exact compact window.");

        await window.ActivateCaptionCloseAsync(token);
    }
}
