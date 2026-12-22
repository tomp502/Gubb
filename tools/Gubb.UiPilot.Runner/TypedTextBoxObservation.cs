using System.Diagnostics;
using Gubb.UiPilot;

internal static class TypedTextBoxObservation
{
    internal static Task RequireAsync(GubbTestElement element, string expected, CancellationToken token) =>
        RequireAsync(element.ReadTextStateAsync, expected, token);

    internal static Task RequireAsync(GubbTestTarget target, string expected, CancellationToken token) =>
        RequireAsync(target.ReadTextStateAsync, expected, token);

    private static async Task RequireAsync(
        Func<CancellationToken, Task<GubbTestTextState>> readTextState,
        string expected,
        CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        GubbTestTextState state;

        while (true)
        {
            state = await readTextState(token);
            if (state.Kind != "TextBox" || state.IsMasked || state.TextOmitted ||
                state.Text is not { } text || state.TextLength is not { } textLength || textLength != text.Length)
                throw new InvalidOperationException($"Expected an ordinary TextBox text state, observed '{state}'.");

            if (text == expected)
                return;
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(2))
                throw new InvalidOperationException($"Expected TextBox contents '{expected}', observed '{text}'.");

            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }
    }
}
