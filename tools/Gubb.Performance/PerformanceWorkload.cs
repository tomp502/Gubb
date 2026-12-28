using System.Diagnostics;

internal static class PerformanceWorkload
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!TryRead(args, out WorkloadOptions? options, out string? error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        string outputPath = options!.OutputPath ?? PerformanceResults.NewFreshOutputPath("workload", ".json");
        if (File.Exists(outputPath) || Directory.Exists(outputPath))
        {
            Console.Error.WriteLine($"The output file must be new: {outputPath}");
            return 2;
        }

        try
        {
            string repositoryRoot = FindRepositoryRoot();
            int exitCode = options.Operation switch
            {
                "capture" => await RunControlCaptureAsync(repositoryRoot, outputPath, options),
                "grid-scroll" or "editor-edit" or "editor-edit-wrapped" or "css-paint" or "svg-icon" or "pointer-move" => await RunControlWorkloadAsync(repositoryRoot, outputPath, options),
                _ => await RunFrameworkOperationAsync(repositoryRoot, outputPath, options)
            };

            if (File.Exists(outputPath))
                PerformanceResults.PrintSavedSummary(outputPath, Console.Out);
            else
            {
                Console.WriteLine("No result file was saved.");
                if (exitCode == 0)
                {
                    Console.Error.WriteLine("The workload exited successfully without writing its result file.");
                    return 1;
                }
            }

            return exitCode;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Workload failed: {exception.Message}");
            Console.WriteLine(File.Exists(outputPath) ? $"Saved result: {outputPath}" : "No result file was saved.");
            return 1;
        }
    }

    internal static bool TryRead(string[] args, out WorkloadOptions? options, out string? error)
    {
        options = null;
        error = null;
        string? operation = null;
        string? outputPath = null;
        var forwardedArguments = new List<string>();

        for (int index = 0; index < args.Length; index++)
        {
            string name = args[index];
            if (index + 1 >= args.Length)
                return Fail($"Missing a value after {name}.", out error);

            string value = args[++index];
            switch (name)
            {
                case "--operation" when operation is null && IsOperation(value):
                    operation = value;
                    break;
                case "--operation":
                    return Fail("Specify one supported --operation: label, grid, style, layout, text, grid-scroll, editor-edit, editor-edit-wrapped, css-paint, svg-icon, pointer-move, capture or all.", out error);
                case "--output" when outputPath is null && !string.IsNullOrWhiteSpace(value):
                    try
                    {
                        outputPath = Path.GetFullPath(value);
                    }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return Fail($"The output path is invalid: {exception.Message}", out error);
                    }
                    break;
                case "--output":
                    return Fail("Specify one non-empty --output path.", out error);
                default:
                    forwardedArguments.Add(name);
                    forwardedArguments.Add(value);
                    break;
            }
        }

        if (operation is null)
            return Fail("Specify --operation.", out error);

        options = new WorkloadOptions(operation, forwardedArguments.ToArray(), outputPath);
        return true;
    }

    private static async Task<int> RunFrameworkOperationAsync(string repositoryRoot, string outputPath, WorkloadOptions options)
    {
        string projectPath = Path.Combine(repositoryRoot, "benchmarks", "FrameworkOperations", "Gubb.FrameworkOperations.csproj");
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repositoryRoot,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--project");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add("--operation");
        startInfo.ArgumentList.Add(options.Operation);
        foreach (string argument in options.Parameters)
            startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(outputPath);
        return await StartChildAsync(startInfo);
    }

    private static async Task<int> RunControlCaptureAsync(string repositoryRoot, string outputPath, WorkloadOptions options)
    {
        return await RunControlFixtureAsync(repositoryRoot, outputPath, options,
            "Gubb.Tests.FrameworkControlCaptureBenchmark.CaptureControlFrameInReleaseBatches", "GUBB_FRAMEWORK_CAPTURE_");
    }

    private static async Task<int> RunControlWorkloadAsync(string repositoryRoot, string outputPath, WorkloadOptions options)
    {
        return await RunControlFixtureAsync(repositoryRoot, outputPath, options,
            "Gubb.Tests.FrameworkControlCaptureBenchmark.RunFrameworkWorkloadInReleaseBatches", "GUBB_FRAMEWORK_WORKLOAD_");
    }

    private static async Task<int> RunControlFixtureAsync(string repositoryRoot, string outputPath, WorkloadOptions options,
        string fixtureMethod, string environmentPrefix)
    {
        string projectPath = Path.Combine(repositoryRoot, "tests", "Gubb.Tests", "Gubb.Tests.csproj");
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repositoryRoot,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("test");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("--filter");
        startInfo.ArgumentList.Add($"FullyQualifiedName={fixtureMethod}");
        startInfo.Environment[environmentPrefix + "OUTPUT"] = outputPath;
        startInfo.Environment.Remove(environmentPrefix + "COUNT");
        startInfo.Environment.Remove(environmentPrefix + "WARMUP");
        startInfo.Environment.Remove(environmentPrefix + "REPEATS");
        if (environmentPrefix == "GUBB_FRAMEWORK_WORKLOAD_")
            startInfo.Environment[environmentPrefix + "OPERATION"] = options.Operation;
        Dictionary<string, string> controlOptions = ReadControlOptions(options.Parameters, options.Operation);
        if (controlOptions.TryGetValue("--count", out string? count))
            startInfo.Environment[environmentPrefix + "COUNT"] = count;
        if (controlOptions.TryGetValue("--warmup", out string? warmup))
            startInfo.Environment[environmentPrefix + "WARMUP"] = warmup;
        if (controlOptions.TryGetValue("--repeats", out string? repeats))
            startInfo.Environment[environmentPrefix + "REPEATS"] = repeats;
        return await StartChildAsync(startInfo);
    }

    private static async Task<int> StartChildAsync(ProcessStartInfo startInfo)
    {
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the .NET workload process.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static bool IsOperation(string value) => value is "label" or "grid" or "style" or "layout" or "text" or "capture" or "grid-scroll" or "editor-edit" or "editor-edit-wrapped" or "css-paint" or "svg-icon" or "pointer-move" or "all";

    private static Dictionary<string, string> ReadControlOptions(string[] arguments, string kind)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int index = 0; index < arguments.Length; index += 2)
        {
            string name = arguments[index];
            if (index + 1 >= arguments.Length || options.ContainsKey(name))
                throw new ArgumentException($"Missing or repeated {kind} option: {name}.");

            string value = arguments[index + 1];
            if (name is not ("--count" or "--warmup" or "--repeats"))
                throw new ArgumentException($"Unsupported control {kind} option: {name}.");
            options.Add(name, value);
        }

        return options;
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            DirectoryInfo? directory = new(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Gubb.slnx")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not find the Gubb repository root from the current directory or Gubb.Performance output directory.");
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    internal sealed record WorkloadOptions(string Operation, string[] Parameters, string? OutputPath);
}
