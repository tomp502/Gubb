using Gubb.Testing;

internal static class TextEditorMiddleScrollCase
{
    private const string EditorId = "text-editor-theme-editor";
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement editor = window.ById(EditorId);
        await editor.ClickAsync(token);
        await editor.ExpectFocusedAsync(token);
        GubbTestTextState before = await editor.ReadTextStateAsync(token);
        GubbTestTextEditorScrollFingerprintState initial = await editor.ReadTextEditorScrollFingerprintAsync(token);
        Require(before.Kind == "TextEditor" && before.TextOmitted && before.Text is null &&
            before.TextLength == initial.TextLength && initial.TextLength > 4096 &&
            initial.TextFingerprint.Length == 64,
            "The opted-in TextEditor did not expose the expected bounded long-document snapshot.");
        Require(initial.VerticalUpperBound > initial.ViewportHeight &&
            initial.VerticalOffset < initial.VerticalUpperBound - 12,
            "The editor did not start with a usable downward scroll range away from its upper bound.");

        double x = initial.ViewportClipLeft + initial.ViewportClipWidth / 2;
        double anchorY = initial.ViewportClipTop + initial.ViewportClipHeight * 0.45;
        double displacement = Math.Min(48, initial.ViewportClipHeight * 0.35);
        Require(displacement > 12 && anchorY + displacement < initial.ViewportClipTop + initial.ViewportClipHeight - 4,
            "The TextEditor viewport is too short for a bounded middle auto-scroll gesture.");
        await editor.MiddleClickTextEditorWindowRelativeAsync(x, anchorY, token);
        GubbTestTextEditorScrollFingerprintState anchored = await editor.ReadTextEditorScrollFingerprintAsync(token);
        if (anchored.PointerX is not double anchorX || anchored.PointerY is not double anchorPointerY)
            throw new InvalidOperationException("The Win32 host did not report the pointer after the middle-button pair.");
        await editor.MovePointerWithinTextEditorWindowRelativeAsync(anchorX, anchorPointerY + displacement, token);

        GubbTestTextEditorScrollFingerprintState moved = initial;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        while (moved.VerticalOffset <= initial.VerticalOffset + 1)
        {
            await Task.Delay(75, timeout.Token);
            moved = await editor.ReadTextEditorScrollFingerprintAsync(timeout.Token);
            Require(moved.PointerX is double movedX && moved.PointerY is double movedY &&
                Math.Abs(movedX - anchorX) < 1.5 &&
                Math.Abs(movedY - (anchorPointerY + displacement)) < 1.5,
                "The pointer left the verified displaced client point during auto-scroll.");
        }
        double finalPointerX = moved.PointerX!.Value;
        double finalPointerY = moved.PointerY!.Value;
        Require(finalPointerY - anchorPointerY > 12,
            "The native pointer projection did not preserve the required middle-button displacement.");

        await window.PressAsync(GubbTestKey.Escape, token);
        await editor.ExpectFocusedAsync(token);
        GubbTestTextState after = await editor.ReadTextStateAsync(token);
        Require(after == before, "Middle auto-scroll or Escape changed the TextEditor text, caret or selection.");
        GubbTestTextEditorScrollFingerprintState settled = await editor.ReadTextEditorScrollFingerprintAsync(token);
        await Task.Delay(120, token);
        GubbTestTextEditorScrollFingerprintState repeated = await editor.ReadTextEditorScrollFingerprintAsync(token);
        Require(settled.VerticalOffset > initial.VerticalOffset &&
            settled.TextLength == initial.TextLength && settled.TextFingerprint == initial.TextFingerprint &&
            settled.VerticalOffset == repeated.VerticalOffset && settled.PointerX == finalPointerX &&
            settled.PointerY == finalPointerY && repeated.PointerX == finalPointerX &&
            repeated.PointerY == finalPointerY && repeated.TextFingerprint == initial.TextFingerprint &&
            repeated.TextLength == initial.TextLength,
            "Escape did not leave a stable vertical offset with the pointer still displaced inside the client.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
