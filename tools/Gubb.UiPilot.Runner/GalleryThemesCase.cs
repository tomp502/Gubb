using Gubb.UiPilot;

internal static class GalleryThemesCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await window.ById("combined-theme-readout").ExpectTextAsync("Theme: Gubb Dark", token);

        await CombinedGalleryCase.SelectThemeAsync(window, "Windows XP Blue", 1, 2, token);
        await CombinedGalleryCase.SelectThemeAsync(window, "Windows 7", 2, 3, token);
        await CombinedGalleryCase.SelectThemeAsync(window, "Gubb Dark (Modern)", 3, 4, token);
        await CombinedGalleryCase.SelectThemeAsync(window, "Gubb Dark", 4, 1, token);
        await CombinedGalleryCase.SelectThemeAsync(window, "Gubb Light", 1, 0, token);
    }
}
