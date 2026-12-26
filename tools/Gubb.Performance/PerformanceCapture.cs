using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;

internal sealed record CaptureOptions(int ProcessId, TimeSpan Duration, string OutputPath, bool Detailed);
internal sealed record CaptureOutcome(bool Complete, bool Cancelled, string? IncompleteReason, string OutputPath, string? TracePath);
internal sealed record TargetReport(int ProcessId, string Name, string? Path, string StartedAtUtc);
internal sealed record SettingsReport(bool Detailed, string Counters, string[] DetailedProviders, string CaptureMode);
internal sealed record EnvironmentReport(string OperatingSystem, string CollectorRuntime, string CollectorArchitecture, string CollectorVersion);
internal sealed record ToolReport(string Version, string DiagnosticsClientAssemblyVersion, string TraceEventAssemblyVersion);
internal sealed record CaptureReport(int SchemaVersion, bool Complete, string? IncompleteReason, string StartedAtUtc,
    double ActualDurationSeconds, double? RequestedDurationSeconds, TargetReport Target, SettingsReport Settings,
    EnvironmentReport Environment, ToolReport Tool, MetricReport[] Metrics, GubbWorkReport GubbWork, string? TraceFile,
    long EventsLost, JourneyReport? Journey = null);
internal sealed record JourneyReport(string Case, string Status, string? Error, string StartedAtUtc,
    string EndedAtUtc, JsonElement Window, JsonElement? FrameCapture, double? DurationSeconds,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string>? WorkloadFacts = null);

internal static class PerformanceCapture
{
    internal static async Task<CaptureOutcome> CaptureAsync(CaptureOptions options, CancellationToken cancellationToken)
        => await CaptureCoreAsync(options, cancellationToken, workload: null, journeyCase: null, window: null);

    internal static async Task<CaptureOutcome> CaptureJourneyAsync(CaptureOptions options, string caseName,
        JsonElement window, Func<CancellationToken, Task<JsonElement>> workload, CancellationToken cancellationToken,
        Func<IReadOnlyDictionary<string, string>>? readWorkloadFacts = null)
        => await CaptureCoreAsync(options, cancellationToken, workload, caseName, window, readWorkloadFacts);

    internal static string? ValidateOutputPaths(string outputPath, bool detailed)
    {
        string fullOutputPath = Path.GetFullPath(outputPath);
        string? outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
            throw new DirectoryNotFoundException("The output directory does not exist.");

        string? tracePath = detailed ? Path.ChangeExtension(fullOutputPath, ".nettrace") : null;
        if (File.Exists(fullOutputPath) || Directory.Exists(fullOutputPath))
            throw new IOException("The JSON output already exists. Choose a fresh path.");
        if (tracePath is not null && (File.Exists(tracePath) || Directory.Exists(tracePath)))
            throw new IOException("The .nettrace output already exists. Choose a fresh JSON path.");
        if (tracePath is not null && string.Equals(fullOutputPath, tracePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("The JSON and .nettrace paths must be different.");
        return tracePath;
    }

    private static async Task<CaptureOutcome> CaptureCoreAsync(CaptureOptions options, CancellationToken cancellationToken,
        Func<CancellationToken, Task<JsonElement>>? workload, string? journeyCase, JsonElement? window,
        Func<IReadOnlyDictionary<string, string>>? readWorkloadFacts = null)
    {
        string? tracePath = ValidateOutputPaths(options.OutputPath, options.Detailed);

        using Process target = Process.GetProcessById(options.ProcessId);
        DateTime targetStartTimeUtc = target.StartTime.ToUniversalTime();
        string targetName = target.ProcessName;
        string? targetPath = TryGetTargetPath(target);

        var providers = new List<EventPipeProvider>
        {
            new("System.Runtime", EventLevel.Informational, 0,
                new Dictionary<string, string> { ["EventCounterIntervalSec"] = "1" })
        };
        if (options.Detailed)
        {
            providers.Add(new EventPipeProvider("Gubb-BenchmarkWorkTrace", EventLevel.Verbose));
            providers.Add(new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Verbose,
                (long)(ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Loader)));
            providers.Add(new EventPipeProvider("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational));
        }

        using var session = new DiagnosticsClient(options.ProcessId).StartEventPipeSession(providers, requestRundown: options.Detailed);
        string startedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var elapsed = Stopwatch.StartNew();
        await using var traceFile = tracePath is null ? null : new FileStream(tracePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        Stream drainStream = traceFile is null ? session.EventStream : new TeeReadStream(session.EventStream, traceFile);
        using var source = new EventPipeEventSource(drainStream);
        var metrics = new CaptureMetrics();
        source.Dynamic.All += metrics.Accept;
        Task parser = Task.Factory.StartNew(source.Process, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool cancelled = false;
        string? captureError = null;
        Exception? workloadError = null;
        JsonElement? frameCapture = null;
        string? journeyStartedAtUtc = null;
        string? journeyEndedAtUtc = null;
        double? journeyDurationSeconds = null;
        double actualDurationSeconds;

        try
        {
            if (workload is null)
            {
                Task delay = Task.Delay(options.Duration, cancellationToken);
                Task completed = await Task.WhenAny(delay, parser);
                if (completed == parser)
                {
                    await parser;
                    throw new EndOfStreamException("The EventPipe stream ended before the requested duration.");
                }
                await delay;
            }
            else
            {
                journeyStartedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                using var journeyCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var journeyElapsed = Stopwatch.StartNew();
                try
                {
                    Task<JsonElement> journey = workload(journeyCancellation.Token);
                    Task completed = await Task.WhenAny(journey, parser);
                    if (completed == parser)
                    {
                        try
                        {
                            await parser;
                        }
                        catch (Exception exception)
                        {
                            captureError = exception.Message;
                        }
                        captureError ??= "The EventPipe stream ended before the journey completed.";
                        journeyCancellation.Cancel();
                    }
                    try
                    {
                        frameCapture = await journey;
                    }
                    catch (Exception exception)
                    {
                        workloadError = exception;
                        cancelled = exception is OperationCanceledException && cancellationToken.IsCancellationRequested;
                    }
                }
                finally
                {
                    journeyElapsed.Stop();
                    journeyDurationSeconds = journeyElapsed.Elapsed.TotalSeconds;
                    journeyEndedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception exception)
        {
            captureError = exception.Message;
        }
        finally
        {
            elapsed.Stop();
            actualDurationSeconds = elapsed.Elapsed.TotalSeconds;
            try
            {
                await Task.Run(session.Stop).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception exception)
            {
                captureError ??= exception.Message;
            }

            bool parserFinished = false;
            try
            {
                await parser.WaitAsync(TimeSpan.FromSeconds(10));
                parserFinished = true;
            }
            catch (Exception exception)
            {
                captureError ??= exception.Message;
            }

            if (!parserFinished)
            {
                try
                {
                    session.EventStream.Dispose();
                    await parser.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (Exception exception)
                {
                    captureError ??= $"The EventPipe reader did not stop cleanly: {exception.Message}";
                }
            }

            if (traceFile is not null)
                await traceFile.FlushAsync();
        }

        long eventsLost = source.EventsLost;
        if (eventsLost > 0)
            captureError ??= $"EventPipe reported {eventsLost} lost events.";

        bool complete = !cancelled && captureError is null && workloadError is null;
        IReadOnlyDictionary<string, string>? workloadFacts = null;
        if (complete && readWorkloadFacts is { } readFacts)
        {
            try
            {
                workloadFacts = readFacts();
            }
            catch (Exception exception)
            {
                complete = false;
                captureError = exception.Message;
            }
        }

        string? incompleteReason = cancelled ? "cancelled" : captureError ?? workloadError?.Message;
        JourneyReport? journeyReport = workload is null ? null : new JourneyReport(journeyCase!,
            complete ? "complete" : "incomplete", incompleteReason,
            journeyStartedAtUtc!, journeyEndedAtUtc!, window!.Value, frameCapture, journeyDurationSeconds,
            workloadFacts);
        var report = new CaptureReport(
            SchemaVersion: 1,
            Complete: complete,
            IncompleteReason: incompleteReason,
            StartedAtUtc: startedAtUtc,
            ActualDurationSeconds: actualDurationSeconds,
            RequestedDurationSeconds: workload is null ? options.Duration.TotalSeconds : null,
            Target: new TargetReport(options.ProcessId, targetName, targetPath,
                targetStartTimeUtc.ToString("O", CultureInfo.InvariantCulture)),
            Settings: new SettingsReport(options.Detailed, "System.Runtime EventCounters; 1 second interval",
                options.Detailed ? ["Gubb-BenchmarkWorkTrace", "Microsoft-Windows-DotNETRuntime", "Microsoft-DotNETCore-SampleProfiler"] : [],
                workload is null ? "duration" : "journey"),
            Environment: new EnvironmentReport(Environment.OSVersion.ToString(), RuntimeInformation.FrameworkDescription,
                RuntimeInformation.ProcessArchitecture.ToString(), Environment.Version.ToString()),
            Tool: new ToolReport(typeof(PerformanceCapture).Assembly.GetName().Version?.ToString() ?? "unknown",
                typeof(DiagnosticsClient).Assembly.GetName().Version?.ToString() ?? "unknown",
                typeof(EventPipeEventSource).Assembly.GetName().Version?.ToString() ?? "unknown"),
            Metrics: metrics.Snapshot(),
            GubbWork: metrics.SnapshotGubb(),
            TraceFile: tracePath,
            EventsLost: eventsLost,
            Journey: journeyReport);

        await using var output = new FileStream(options.OutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(output, report, new JsonSerializerOptions { WriteIndented = true });
        if (workloadError is not null)
            ExceptionDispatchInfo.Capture(workloadError).Throw();
        return new CaptureOutcome(complete, cancelled, incompleteReason, options.OutputPath, tracePath);
    }

    private static string? TryGetTargetPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }
}

internal sealed class TeeReadStream(Stream input, Stream output) : Stream
{
    public override bool CanRead => input.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int bytesRead = input.Read(buffer, offset, count);
        if (bytesRead > 0)
            output.Write(buffer, offset, bytesRead);
        return bytesRead;
    }

    public override int Read(Span<byte> buffer)
    {
        int bytesRead = input.Read(buffer);
        if (bytesRead > 0)
            output.Write(buffer[..bytesRead]);
        return bytesRead;
    }

    public override void Flush() => output.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
