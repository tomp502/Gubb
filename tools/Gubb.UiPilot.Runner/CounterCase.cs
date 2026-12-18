using Gubb.UiPilot;

internal static class CounterCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement count = window.ById("count");
        GubbTestElement increment = window.ById("increment");

        await count.ExpectTextAsync("Count: 7", token);
        await increment.ClickAsync(token);
        await count.ExpectTextAsync("Count: 8", token);
        await increment.ClickAsync(token);
        await count.ExpectTextAsync("Count: 9", token);
    }

    internal static async Task RunInspectionAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement count = window.ById("count");
        GubbTestElement increment = window.ById("increment");

        try
        {
            await count.ExpectTextAsync("Count: 7", token);
            await increment.ClickAsync(token);
            await count.ExpectTextAsync("Count: 8", token);
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            await increment.ClickAsync(token);
            await count.ExpectTextAsync("Count: 9", token);
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            await increment.ClickAsync(token);
            await count.ExpectTextAsync("Count: 10", token);
            Console.Error.WriteLine("counter-inspect: Count: 10 confirmed; holding the window for visual inspection.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("counter-inspect: an action failed or its result was not confirmed; no further input will be sent.");
        }

        Console.Error.WriteLine("counter-inspect: holding the owned run; close the window or cancel the runner to finish.");
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }
}
