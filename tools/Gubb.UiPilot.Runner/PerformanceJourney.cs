using System.Runtime.ExceptionServices;
using System.Text.Json;
using Gubb.UiPilot;

internal static class PerformanceJourney
{
    internal static async Task RunAsync(GubbTestWindow window, string caseName,
        PerformanceRunnerOptions options, Func<CancellationToken, Task> workload, CancellationToken token,
        Func<IReadOnlyDictionary<string, string>>? readWorkloadFacts = null)
    {
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        if (geometry.ProcessId == 0)
            throw new InvalidDataException("The authenticated main window did not report its owning process ID.");

        JsonElement windowIdentity = JsonSerializer.SerializeToElement(new
        {
            id = geometry.Id,
            handle = geometry.Handle,
            processId = geometry.ProcessId,
            host = geometry.Host,
            renderer = geometry.Renderer,
            frame = geometry.Frame,
            scale = geometry.Scale,
            contentWidth = geometry.ContentWidth,
            contentHeight = geometry.ContentHeight,
            pixelWidth = geometry.PixelWidth,
            pixelHeight = geometry.PixelHeight,
            revision = geometry.Revision
        });
        var captureOptions = new CaptureOptions(checked((int)geometry.ProcessId), TimeSpan.Zero,
            options.OutputPath, options.Detailed);

        CaptureOutcome outcome = await PerformanceCapture.CaptureJourneyAsync(captureOptions, caseName,
            windowIdentity, async captureToken =>
            {
                await window.BeginPerformanceCaptureAsync(captureToken);
                Exception? workloadError = null;
                JsonElement? frameCapture = null;
                try
                {
                    await workload(captureToken);
                }
                catch (Exception exception)
                {
                    workloadError = exception;
                }

                try
                {
                    using var endCapture = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    frameCapture = await window.EndPerformanceCaptureAsync(endCapture.Token);
                }
                catch (Exception exception)
                {
                    if (workloadError is null)
                        workloadError = exception;
                }

                if (workloadError is not null)
                    ExceptionDispatchInfo.Capture(workloadError).Throw();
                return frameCapture ?? JsonSerializer.SerializeToElement(new
                {
                    status = "incomplete",
                    owner = "UiPilot.Runner",
                    reason = "The frame capture did not return a result."
                });
            }, token, readWorkloadFacts);

        Console.Error.WriteLine($"Performance evidence: {outcome.OutputPath}");
        if (!outcome.Complete)
            throw new InvalidDataException($"Performance capture was incomplete: {outcome.IncompleteReason ?? "unknown reason"}.");
    }
}
