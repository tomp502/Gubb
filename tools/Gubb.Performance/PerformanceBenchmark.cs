using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal static class PerformanceBenchmark
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static async Task<int> RunAsync(string[] args)
    {
        if (!TryRead(args, out BenchmarkOptions? options, out string? error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;

        try
        {
            BenchmarkReport report = await RunAsync(options!, cancellation.Token);
            string reportPath = Path.Combine(options!.OutputDirectory, "benchmark.json");
            PerformanceResults.PrintSavedSummary(reportPath, Console.Out);
            return report.Cancelled ? 130 : report.Runs.Any(run => run.Status != "complete") ? 1 : 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Benchmark cancelled. Completed run evidence is retained.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Benchmark failed: {exception.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    internal static bool TryRead(string[] args, out BenchmarkOptions? options, out string? error)
    {
        options = null;
        error = null;
        string? runner = null;
        string? app = null;
        string? caseName = null;
        string? output = null;
        int repetitions = 1;
        bool repetitionsSpecified = false;
        bool detailed = false;

        int separator = Array.IndexOf(args, "--");
        string[] ownArgs = separator < 0 ? args : args[..separator];
        string[] childArgs = separator < 0 ? [] : args[(separator + 1)..];
        for (int index = 0; index < ownArgs.Length; index++)
        {
            string name = ownArgs[index];
            if (name == "--detailed")
            {
                if (detailed) return Fail("Specify --detailed once.", out error);
                detailed = true;
                continue;
            }

            if (index + 1 >= ownArgs.Length) return Fail($"Missing a value after {name}.", out error);
            string value = ownArgs[++index];
            switch (name)
            {
                case "--runner" when runner is null: runner = value; break;
                case "--app" when app is null: app = value; break;
                case "--case" when caseName is null: caseName = value; break;
                case "--output" when output is null: output = value; break;
                case "--repetitions" when !repetitionsSpecified && int.TryParse(value, out int count) && count > 0 && count <= 100:
                    repetitions = count;
                    repetitionsSpecified = true;
                    break;
                case "--repetitions": return Fail("--repetitions must be between 1 and 100 and specified once.", out error);
                default: return Fail($"Unknown or repeated option: {name}.", out error);
            }
        }

        if (runner is null || app is null || caseName is null)
            return Fail("Specify --runner, --app and --case.", out error);

        output ??= PerformanceResults.NewFreshOutputPath("benchmark", "");

        try
        {
            runner = Path.GetFullPath(runner);
            app = Path.GetFullPath(app);
            output = Path.GetFullPath(output);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Fail($"An input path is invalid: {exception.Message}", out error);
        }

        if (!File.Exists(runner)) return Fail("The UiPilot Runner DLL does not exist.", out error);
        if (!File.Exists(app)) return Fail("The application apphost or assembly does not exist.", out error);
        if (Directory.Exists(output) || File.Exists(output)) return Fail("The output directory must be new.", out error);
        if (string.IsNullOrWhiteSpace(caseName)) return Fail("--case must not be empty.", out error);

        options = new BenchmarkOptions(runner, app, caseName, repetitions, output, detailed, childArgs);
        return true;
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static async Task<BenchmarkReport> RunAsync(BenchmarkOptions options, CancellationToken token)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        string? runnerSha256 = TryHashFile(options.Runner);
        var runs = new List<BenchmarkRun>();
        bool cancelled = false;

        for (int repetition = 1; repetition <= options.Repetitions; repetition++)
        {
            string phase = repetition == 1 ? "first" : "repeat";
            try
            {
                token.ThrowIfCancellationRequested();
                runs.Add(await RunOneAsync(options, repetition, phase, token));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                runs.Add(CancelledRun(options, repetition, phase));
                break;
            }
        }

        var report = new BenchmarkReport(
            "gubb-performance-benchmark",
            1,
            DateTimeOffset.UtcNow,
            options.CaseName,
            options.Repetitions,
            options.Detailed,
            new MachineFacts(Environment.MachineName, Environment.OSVersion.ToString(), Environment.Version.ToString()),
            options.App,
            options.Runner,
            options.ChildArguments,
            runnerSha256,
            runs.ToArray(),
            cancelled);
        string reportPath = Path.Combine(options.OutputDirectory, "benchmark.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, JsonOptions), CancellationToken.None);
        return report;
    }

    private static BenchmarkRun CancelledRun(BenchmarkOptions options, int repetition, string phase)
    {
        string directory = RunDirectory(options, repetition);
        using JsonDocument? capture = ReadEvidence(Path.Combine(directory, "capture.json"));
        using JsonDocument? receipt = ReadEvidence(Path.Combine(directory, "receipt.json"));
        return new BenchmarkRun(repetition, phase, "incomplete", "Benchmark cancelled while this run was active.",
            TryHashFile(options.App), ReadBinaries(options.App), null, File.Exists(Path.Combine(directory, "capture.nettrace")) ? "capture.nettrace" : null,
            capture?.RootElement.Clone(), receipt?.RootElement.Clone());
    }

    private static async Task<BenchmarkRun> RunOneAsync(BenchmarkOptions options, int repetition, string phase, CancellationToken token)
    {
        string runDirectory = RunDirectory(options, repetition);
        Directory.CreateDirectory(runDirectory);
        string capturePath = Path.Combine(runDirectory, "capture.json");
        string receiptPath = Path.Combine(runDirectory, "receipt.json");
        string stdoutPath = Path.Combine(runDirectory, "stdout.txt");
        string stderrPath = Path.Combine(runDirectory, "stderr.txt");
        string tracePath = Path.Combine(runDirectory, "capture.nettrace");
        string? appSha256 = TryHashFile(options.App);
        BinaryHash[] binaries = ReadBinaries(options.App);

        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(options.Runner);
        start.ArgumentList.Add(options.CaseName);
        start.ArgumentList.Add("--app");
        start.ArgumentList.Add(options.App);
        start.ArgumentList.Add("--performance");
        start.ArgumentList.Add(capturePath);
        if (options.Detailed) start.ArgumentList.Add("--detailed");
        if (options.ChildArguments.Length > 0)
        {
            start.ArgumentList.Add("--");
            foreach (string childArgument in options.ChildArguments) start.ArgumentList.Add(childArgument);
        }

        string stdout = "";
        string stderr = "";
        int? exitCode = null;
        string? failure = null;
        Process? activeProcess = null;
        Task<string>? stdoutTask = null;
        Task<string>? stderrTask = null;
        try
        {
            activeProcess = Process.Start(start) ?? throw new InvalidOperationException("Could not start UiPilot Runner.");
            stdoutTask = activeProcess.StandardOutput.ReadToEndAsync();
            stderrTask = activeProcess.StandardError.ReadToEndAsync();
            await activeProcess.WaitForExitAsync(token);
            stdout = await stdoutTask;
            stderr = await stderrTask;
            exitCode = activeProcess.ExitCode;
            await File.WriteAllTextAsync(stdoutPath, stdout, token);
            await File.WriteAllTextAsync(stderrPath, stderr, token);
            string? receiptLine = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(line => line.StartsWith("{", StringComparison.Ordinal));
            if (receiptLine is not null) await File.WriteAllTextAsync(receiptPath, receiptLine, token);
            if (exitCode != 0) failure = $"UiPilot Runner exited with code {exitCode}.";
        }
        catch (OperationCanceledException)
        {
            if (activeProcess is { HasExited: false })
            {
                activeProcess.Kill(entireProcessTree: true);
                await activeProcess.WaitForExitAsync(CancellationToken.None);
            }
            if (stdoutTask is not null) stdout = await stdoutTask;
            if (stderrTask is not null) stderr = await stderrTask;
            stderr += Environment.NewLine + "Benchmark cancelled while this run was active.";
            await File.WriteAllTextAsync(stderrPath, stderr, CancellationToken.None);
            await File.WriteAllTextAsync(stdoutPath, stdout, CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            failure = exception.Message;
            await File.WriteAllTextAsync(stdoutPath, stdout, CancellationToken.None);
            await File.WriteAllTextAsync(stderrPath, exception.ToString(), CancellationToken.None);
        }
        finally
        {
            activeProcess?.Dispose();
        }

        JsonDocument? capture = ReadEvidence(capturePath);
        JsonDocument? receipt = ReadEvidence(receiptPath);
        if (capture is null) failure ??= "The run did not produce capture JSON.";
        if (receipt is null) failure ??= "The run did not produce a UiPilot receipt.";
        else if (Text(receipt.RootElement, "Outcome") != "passed")
            failure = "UiPilot receipt failed: " + (Text(receipt.RootElement, "Error") ?? "no error detail");

        bool completeCapture = capture is not null &&
            capture.RootElement.TryGetProperty("Complete", out JsonElement complete) && complete.ValueKind == JsonValueKind.True &&
            TextAt(capture.RootElement, "Journey", "Status") == "complete";
        bool passedReceipt = receipt is not null && Text(receipt.RootElement, "Outcome") == "passed";
        if (!completeCapture) failure ??= capture is null ? null : Text(capture.RootElement, "IncompleteReason") ?? "Performance capture is incomplete.";
        string status = failure is null && completeCapture && passedReceipt ? "complete" : "incomplete";
        string? reason = failure ?? (capture is not null ? Text(capture.RootElement, "IncompleteReason") : null);

        JsonElement? captureValue = capture?.RootElement.Clone();
        JsonElement? receiptValue = receipt?.RootElement.Clone();
        capture?.Dispose();
        receipt?.Dispose();

        return new BenchmarkRun(repetition, phase, status, reason, appSha256, binaries,
            exitCode, File.Exists(tracePath) ? Path.GetFileName(tracePath) : null, captureValue, receiptValue);
    }

    private static string RunDirectory(BenchmarkOptions options, int repetition) =>
        Path.Combine(options.OutputDirectory, $"run-{repetition:D2}");

    private static BinaryHash[] ReadBinaries(string appPath)
    {
        string directory = Path.GetDirectoryName(appPath)!;
        string assemblyPath = Path.ChangeExtension(appPath, ".dll");
        var paths = new List<string>();
        if (File.Exists(assemblyPath)) paths.Add(assemblyPath);
        foreach (string dependency in Directory.EnumerateFiles(directory, "Gubb*.dll").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!paths.Contains(dependency, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
                paths.Add(dependency);
        }
        return paths.Select(path => (path, sha256: TryHashFile(path)))
            .Where(item => item.sha256 is not null)
            .Select(item => new BinaryHash(Path.GetFileName(item.path), item.sha256!))
            .ToArray();
    }

    private static JsonDocument? ReadEvidence(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonDocument.Parse(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    private static string? TryHashFile(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
    private static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? TextAt(JsonElement root, params string[] path)
    {
        JsonElement value = root;
        foreach (string part in path)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value)) return null;
        }
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    internal sealed record BenchmarkOptions(string Runner, string App, string CaseName, int Repetitions,
        string OutputDirectory, bool Detailed, string[] ChildArguments);

    private sealed record BenchmarkReport(string Kind, int SchemaVersion, DateTimeOffset CreatedAtUtc, string CaseName,
        int RequestedRepetitions, bool Detailed, MachineFacts Machine, string App, string Runner, string[] Arguments,
        string? RunnerSha256, BenchmarkRun[] Runs, bool Cancelled);

    private sealed record MachineFacts(string Name, string Os, string Runtime);
    private sealed record BinaryHash(string Name, string Sha256);
    private sealed record BenchmarkRun(int Repetition, string Phase, string Status, string? Failure, string? AppSha256,
        BinaryHash[] Binaries, int? ExitCode, string? Trace, JsonElement? Capture, JsonElement? Receipt);
}
