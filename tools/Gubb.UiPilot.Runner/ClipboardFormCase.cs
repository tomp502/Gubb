using System.Text;
using Gubb.UiPilot;

internal static class ClipboardFormCase
{
    private const string Seed = "Editable ASCII text with punctuation for Copy.";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        var editor = window.ById("clipboard-editor");
        ExpectEditor(await editor.ReadTextStateAsync(token), Seed, "initial seed");

        await window.ById("clipboard-copy").ClickAsync(token);
        bool wayland = window.WindowInfo?.Host == "Wayland";
        string copyStatus = wayland
            ? "Copy: Submitted - text/plain;charset=utf-8"
            : "Copy: Submitted";
        await window.ById("clipboard-status").ExpectTextAsync(copyStatus, token);

        await window.ById("clipboard-empty").ClickAsync(token);
        ExpectEditor(await editor.ReadTextStateAsync(token), string.Empty, "empty action");

        await window.ById("clipboard-paste").ClickAsync(token);
        string pasteStatus = wayland
            ? "Paste: Success - text/plain;charset=utf-8"
            : "Paste: Success";
        await window.ById("clipboard-status").ExpectTextAsync(pasteStatus, token);
        string result = $"Last successful paste ({Seed.Length} UTF-16 units, {Encoding.UTF8.GetByteCount(Seed)} UTF-8 bytes): {Seed}";
        await window.ById("clipboard-result").ExpectTextAsync(result, token);
        ExpectEditor(await editor.ReadTextStateAsync(token), string.Empty, "paste result");
    }

    private static void ExpectEditor(GubbTestTextState state, string expected, string operation)
    {
        if (state.Kind != "TextBox" || state.IsMasked || state.TextOmitted || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"Clipboard editor state after {operation} did not match the expected text.");
    }
}
