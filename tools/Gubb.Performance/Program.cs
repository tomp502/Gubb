using System.Globalization;

if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    WriteUsage(Console.Out);
    return 0;
}

if (args[0] is "benchmark" or "report" or "compare")
    return await PerformanceResults.RunCommandAsync(args[0], args[1..]);

if (args[0] == "workload")
    return await PerformanceWorkload.RunAsync(args[1..]);

if (args[0] != "capture")
    return UsageError("Expected capture, benchmark, workload, report or compare.");

if (!TryReadOptions(args[1..], out CaptureOptions? options, out string? error))
    return UsageError(error!);

try
{
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += cancelHandler;
    try
    {
        CaptureOutcome outcome = await PerformanceCapture.CaptureAsync(options!, cancellation.Token);
        Console.WriteLine($"Wrote {outcome.OutputPath}");
        if (outcome.TracePath is not null)
            Console.WriteLine($"Wrote {outcome.TracePath}");
        if (!outcome.Complete)
        {
            Console.Error.WriteLine(outcome.IncompleteReason);
            return outcome.Cancelled ? 130 : 1;
        }
    }
    finally
    {
        Console.CancelKeyPress -= cancelHandler;
    }
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Capture cancelled. Any written evidence is marked incomplete.");
    return 130;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Capture failed: {exception.Message}");
    return 1;
}

static void WriteUsage(TextWriter writer)
{
    writer.WriteLine("Capture runtime and Gubb work trace data from an existing local .NET process.");
    writer.WriteLine("Usage: Gubb.Performance capture --pid <pid> --duration <seconds|timespan> --output <new.json> [--detailed]");
    writer.WriteLine("Detailed mode also writes <output-name>.nettrace. Neither file may already exist.");
    writer.WriteLine("Benchmark: Gubb.Performance benchmark --runner <runner.dll> --app <apphost> --case <case> [--repetitions <n>] [--output <new-dir>] [--detailed] [-- <child args>]");
    writer.WriteLine("Workload: Gubb.Performance workload --operation <label|grid|style|layout|text|grid-scroll|editor-edit|editor-edit-wrapped|css-paint|svg-icon|pointer-move|capture|all> [--count <n>] [--warmup <n>] [--repeats <n>] [--output <new.json>]");
    writer.WriteLine("Report: Gubb.Performance report <result.json|file.nettrace> --output <new-dir>");
    writer.WriteLine("Compare: Gubb.Performance compare <before.json> <after.json> --output <new-dir>");
}

static int UsageError(string message)
{
    Console.Error.WriteLine(message);
    WriteUsage(Console.Error);
    return 2;
}

static bool TryReadOptions(string[] arguments, out CaptureOptions? options, out string? error)
{
    options = null;
    error = null;
    int? processId = null;
    TimeSpan? duration = null;
    string? output = null;
    bool detailed = false;

    for (int index = 0; index < arguments.Length; index++)
    {
        string argument = arguments[index];
        if (argument == "--detailed")
        {
            if (detailed)
                return Fail("Specify --detailed once.", out error);
            detailed = true;
            continue;
        }

        if (index + 1 >= arguments.Length)
            return Fail($"Missing a value after {argument}.", out error);

        string value = arguments[++index];
        switch (argument)
        {
            case "--pid" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPid) && parsedPid > 0:
                if (processId is not null)
                    return Fail("Specify --pid once.", out error);
                processId = parsedPid;
                break;
            case "--duration" when TryParseDuration(value, out TimeSpan parsedDuration):
                if (duration is not null)
                    return Fail("Specify --duration once.", out error);
                duration = parsedDuration;
                break;
            case "--output":
                if (output is not null || string.IsNullOrWhiteSpace(value))
                    return Fail("Specify one non-empty --output path.", out error);
                output = Path.GetFullPath(value);
                break;
            case "--pid":
                return Fail("--pid must be a positive process ID.", out error);
            case "--duration":
                return Fail("--duration must be positive, for example 20 or 00:00:20.", out error);
            default:
                return Fail($"Unknown option: {argument}.", out error);
        }
    }

    if (processId is null || duration is null || output is null)
        return Fail("Specify --pid, --duration and --output.", out error);

    options = new CaptureOptions(processId.Value, duration.Value, output, detailed);
    return true;
}

static bool Fail(string message, out string? error)
{
    error = message;
    return false;
}

static bool TryParseDuration(string value, out TimeSpan duration)
{
    const double maximumSeconds = 86_400;
    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
        double.IsFinite(seconds) && seconds > 0 && seconds <= maximumSeconds)
    {
        duration = TimeSpan.FromSeconds(seconds);
        return duration > TimeSpan.Zero;
    }

    return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out duration) &&
        duration > TimeSpan.Zero && duration.TotalSeconds <= maximumSeconds;
}
