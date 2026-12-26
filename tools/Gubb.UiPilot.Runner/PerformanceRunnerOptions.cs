internal sealed record PerformanceRunnerOptions(string OutputPath, bool Detailed)
{
    internal static bool TryRead(string[] arguments, out string[] runnerArguments,
        out PerformanceRunnerOptions? options, out string? error)
    {
        var remaining = new List<string>(arguments.Length);
        string? outputPath = null;
        bool detailed = false;
        error = null;

        for (int index = 0; index < arguments.Length; index++)
        {
            string argument = arguments[index];
            if (argument == "--performance")
            {
                if (outputPath is not null)
                    return Fail("Specify --performance once.", out runnerArguments, out options, out error);
                if (index + 1 >= arguments.Length || string.IsNullOrWhiteSpace(arguments[index + 1]) ||
                    arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
                    return Fail("Specify a fresh JSON path after --performance.", out runnerArguments, out options, out error);
                outputPath = arguments[++index];
                continue;
            }

            if (argument == "--detailed")
            {
                if (detailed)
                    return Fail("Specify --detailed once.", out runnerArguments, out options, out error);
                detailed = true;
                continue;
            }

            remaining.Add(argument);
        }

        if (detailed && outputPath is null)
            return Fail("--detailed requires --performance <fresh.json>.", out runnerArguments, out options, out error);

        if (outputPath is not null)
        {
            try
            {
                outputPath = Path.GetFullPath(outputPath);
                PerformanceCapture.ValidateOutputPaths(outputPath, detailed);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return Fail(exception.Message, out runnerArguments, out options, out error);
            }
        }

        runnerArguments = remaining.ToArray();
        options = outputPath is null ? null : new PerformanceRunnerOptions(outputPath, detailed);
        return true;
    }

    private static bool Fail(string message, out string[] runnerArguments,
        out PerformanceRunnerOptions? options, out string? error)
    {
        runnerArguments = [];
        options = null;
        error = message;
        return false;
    }
}
