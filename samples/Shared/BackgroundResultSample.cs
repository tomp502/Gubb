using Gubb.Controls;
using System.ComponentModel;

namespace Gubb.Playground;

internal static class BackgroundResultSample
{
    internal static void Start(Func<Action, bool> tryPost, Label echo)
    {
        Console.WriteLine($"Background result sample started on UI thread {Environment.CurrentManagedThreadId}.");
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                Console.WriteLine($"Background calculation running on thread {Environment.CurrentManagedThreadId}.");

                long sum = 0;
                for (int value = 1; value <= 1_000_000; value++)
                    sum += value;

                bool accepted = tryPost(() =>
                {
                    echo.Text = $"Background result: {sum}";
                    Console.WriteLine($"Background result callback running on thread {Environment.CurrentManagedThreadId}.");
                });
                Console.WriteLine($"Background result {sum}; post accepted: {accepted}.");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Background result worker failed: {error}");
            }
        });
    }
}
