using Gubb.Testing;

internal static class ToolTipCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        await app.MainWindow.RunToolTipProofAsync(token);
    }
}
