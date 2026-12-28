using System.Diagnostics;
using Gubb.UiPilot;

internal static class ClipboardPasteAssertions
{
    internal static async Task RequireFocusedSelectionAsync(GubbTestElement editor, string replacement,
        string expectedKind, string scope, CancellationToken token)
    {
        await editor.ExpectFocusedAsync(token);
        GubbTestTextState state = await editor.ReadTextStateAsync(token);
        if (state.Kind != expectedKind || state.Text != replacement || state.TextLength != replacement.Length ||
            state.SelectionStart != 0 || state.SelectionLength != replacement.Length)
            throw new InvalidOperationException($"{scope} paste refused because the destination is no longer focused with the expected full selection.");
    }

    internal static async Task WaitForPasteAsync(GubbTestElement editor, string pastedText, string replacement,
        string expectedKind, string scope, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        TimeSpan interval = TimeSpan.FromMilliseconds(30);
        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestTextState state = await editor.ReadTextStateAsync(token);
            if (state.Kind != expectedKind)
                throw new InvalidOperationException($"{scope} paste did not retain the expected editor kind.");

            if (state.Text == pastedText && state.TextLength == pastedText.Length)
                return;

            if (state.Text != replacement || state.TextLength != replacement.Length ||
                state.SelectionStart != 0 || state.SelectionLength != replacement.Length)
                throw new InvalidOperationException($"{scope} paste did not reach the captured selection.");

            await Task.Delay(interval, token);
        }

        throw new TimeoutException($"{scope} paste did not finish within {timeout.TotalSeconds:0} seconds.");
    }
}
