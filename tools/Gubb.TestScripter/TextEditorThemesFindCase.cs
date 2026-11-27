using Gubb.Testing;

internal static class TextEditorThemesFindCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement status = window.ById("text-editor-theme-status");
        await status.ExpectTextAsync("Theme: WinForms Light. Local editor colours are clear.", token);
        GubbTestElement editor = window.ById("text-editor-theme-editor");
        await editor.ClickAsync(token);
        await editor.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlF, token);
        await status.ExpectTextAsync("Save requests 0 · Find requests 1.", token);
    }
}
