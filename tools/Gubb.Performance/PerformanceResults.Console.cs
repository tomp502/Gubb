using System.Globalization;

internal static partial class PerformanceResults
{
    internal static string NewFreshOutputPath(string name, string extension)
    {
        string directory = Path.Combine(Environment.CurrentDirectory, "artifacts", "performance");
        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        string baseName = $"{name}-{timestamp}";
        string path = Path.Combine(directory, baseName + extension);
        for (int suffix = 2; File.Exists(path) || Directory.Exists(path); suffix++)
            path = Path.Combine(directory, $"{baseName}-{suffix}{extension}");
        return path;
    }

    internal static void PrintSavedSummary(string path, TextWriter writer)
    {
        SavedResult result = ReadSavedResult(path).WithRunSummaries();
        writer.WriteLine($"Saved result: {Path.GetFullPath(path)}");

        if (result.Operations.Count > 0)
        {
            PrintFrameworkSummary(result, writer);
            return;
        }

        writer.WriteLine($"EventPipe collection: {EventPipeCollectionMode(result)}");
        int completedRuns = result.Runs.Count(run => run.Status == "complete");
        writer.WriteLine($"Completed runs: {completedRuns}/{result.Runs.Count}");

        foreach (SavedRun run in result.Runs.Where(run => run.Status != "complete"))
        {
            writer.WriteLine($"Failed {run.Phase} run {run.Repetition}: {run.Failure ?? "incomplete capture"}");
            WriteWorkloadFacts([run], writer, "  ");
        }

        foreach (SavedRunGroup group in result.RunSummaries)
        {
            if (group.Status == "summarised")
            {
                bool hasMultipleRuns = group.Runs > 1;
                string summary = hasMultipleRuns ? "; median of available runs" : "";
                writer.WriteLine($"{group.Phase}: {group.CompleteRuns}/{group.Runs} complete{summary}");
                WriteWorkloadFacts(result.Runs.Where(run => run.Phase == group.Phase), writer, "  ");
                WriteFrameOwner(result.Runs.Where(run => run.Phase == group.Phase), writer);

                foreach (SavedMetric metric in group.Metrics.Where(IsConsoleMetric).OrderBy(ConsoleMetricOrder))
                    WriteMetric(writer, metric, hasMultipleRuns);
                continue;
            }

            writer.WriteLine($"{group.Phase}: {group.CompleteRuns}/{group.Runs} complete");
            foreach (SavedRun run in result.Runs.Where(run => run.Phase == group.Phase && run.Status == "complete"))
            {
                writer.WriteLine($"  run {run.Repetition}: completed");
                WriteWorkloadFacts([run], writer, "    ");
                WriteFrameOwner([run], writer, "    ");
                foreach (SavedMetric metric in run.Metrics.Where(IsConsoleMetric).OrderBy(ConsoleMetricOrder))
                    WriteMetric(writer, metric);
            }
        }
    }

    private static void WriteWorkloadFacts(IEnumerable<SavedRun> runs, TextWriter writer, string prefix)
    {
        string? facts = FormatWorkloadFacts(runs);
        if (facts is null)
            return;

        writer.WriteLine($"{prefix}workload facts: {facts}");
    }

    private static void WriteFrameOwner(IEnumerable<SavedRun> runs, TextWriter writer, string prefix = "  ")
    {
        string?[] owners = runs.Select(run => run.FrameOwner).Distinct(StringComparer.Ordinal).ToArray();
        if (owners.Length == 0)
            return;

        string owner = owners.Length == 1 ? owners[0] ?? "unavailable" : "varies between runs";
        writer.WriteLine($"{prefix}frame capture owner: {owner}");
    }

    private static string CollectionMode(bool? detailed) => detailed switch
    {
        true => "detailed",
        false => "light",
        _ => "unknown"
    };

    private static bool? ParseCollectionMode(string? detailed) =>
        bool.TryParse(detailed, out bool mode) ? mode : null;

    private static string EventPipeCollectionMode(SavedResult result)
    {
        bool?[] runModes = result.Runs.Select(run => run.EffectiveDetailed).ToArray();
        bool hasUnknownRuns = runModes.Any(mode => mode is null);
        bool?[] knownModes = runModes
            .Where(value => value is not null).Distinct().ToArray();
        if (knownModes.Length > 1)
            return "varies between runs";

        bool? mode = knownModes.FirstOrDefault() ?? ParseCollectionMode(result.Environment.Detailed);
        string label = CollectionMode(mode);
        return hasUnknownRuns && mode is not null
            ? $"{label} (some runs unknown)"
            : label;
    }

    private static void PrintFrameworkSummary(SavedResult result, TextWriter writer)
    {
        writer.WriteLine($"Framework workload: {result.Count?.ToString("N0", CultureInfo.InvariantCulture) ?? "unavailable"} operations, " +
            $"{result.Warmup?.ToString("N0", CultureInfo.InvariantCulture) ?? "unavailable"} warm-up, " +
            $"{result.Repeats?.ToString("N0", CultureInfo.InvariantCulture) ?? "unavailable"} batches");
        foreach (SavedOperation operation in result.Operations)
        {
            int completedBatches = operation.Batches.Count(batch => batch.ElapsedMilliseconds is not null);
            int completedWork = operation.Batches
                .Where(batch => batch.ElapsedMilliseconds is not null)
                .Sum(batch => batch.AppliedWork ?? 0);
            writer.WriteLine($"{operation.Name}: {completedWork.ToString("N0", CultureInfo.InvariantCulture)} completed operations " +
                $"across {completedBatches}/{operation.Batches.Count} batches");

            foreach (IGrouping<string, SavedMetric> metrics in FrameworkMetrics(operation).GroupBy(metric => metric.Name, StringComparer.Ordinal))
            {
                SavedMetric metric = metrics.First();
                MetricSummary summary = SummariseMetrics(metrics.ToArray());
                WriteMetric(writer, metric with
                {
                    Name = "median " + metric.Name,
                    Value = summary.Median,
                    Samples = summary.Samples
                });
            }

            SavedBatch? failedBatch = operation.Batches.FirstOrDefault(batch => batch.ElapsedMilliseconds is null);
            if (failedBatch is not null)
                writer.WriteLine($"Failed batch {failedBatch.Repeat}: result unavailable.");
        }
    }

    private static bool IsConsoleMetric(SavedMetric metric) =>
        metric.Name is "journey-duration" or "capture-duration" or "cpu-usage" or "working-set" or "gc-heap-size" or
            "alloc-rate" or "frame-successful-host-draws" or "frame-process-allocated-bytes" or "frame-capture-elapsed" ||
        metric.Name.EndsWith("-average", StringComparison.Ordinal) ||
        metric.Name.EndsWith("-peak", StringComparison.Ordinal);

    private static int ConsoleMetricOrder(SavedMetric metric) => metric.Name switch
    {
        "frame-process-allocated-bytes" => 0,
        "frame-capture-elapsed" => 1,
        "alloc-rate" => 2,
        _ => 2
    };

    private static void WriteMetric(TextWriter writer, SavedMetric metric, bool medianAcrossRuns = false)
    {
        string value = metric.Value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "unavailable";
        string unit = string.IsNullOrWhiteSpace(metric.Unit) || metric.Name == "alloc-rate" && metric.Value is null
            ? ""
            : $" {metric.Unit}";
        string name = metric.Name switch
        {
            "journey-duration" => "journey duration",
            "capture-duration" => "capture duration",
            "cpu-usage" => "cpu-usage (latest sample)",
            "working-set" => "working-set (latest sample)",
            "gc-heap-size" => "gc-heap-size (latest sample)",
            "alloc-rate" when medianAcrossRuns => "observed allocation bytes per run",
            "alloc-rate" => "observed allocation bytes",
            "frame-capture-elapsed" => "frame capture elapsed",
            "frame-process-allocated-bytes" => "estimated managed bytes allocated during frame capture",
            _ => metric.Name
        };
        string samples = "";
        if (metric.Value is not null && metric.Samples is not null &&
            metric.Name is not ("journey-duration" or "capture-duration" or "frame-successful-host-draws" or
                "frame-process-allocated-bytes" or "frame-capture-elapsed"))
        {
            string sampleKind = "counter samples";
            if (metric.Name == "alloc-rate")
                sampleKind = "observed increments";
            else if (metric.Name.StartsWith("median ", StringComparison.Ordinal))
                sampleKind = "applied operations";
            else if (metric.Name.StartsWith("frame-", StringComparison.Ordinal))
                sampleKind = "frame samples";

            string scope = medianAcrossRuns ? " across runs" : "";
            samples = $" ({metric.Samples.Value.ToString("0.###", CultureInfo.InvariantCulture)} {sampleKind}{scope})";
        }
        writer.WriteLine($"  {name}: {value}{unit}{samples}");
        if (metric.Aggregation?.Equals(CaptureMetrics.SumIncrementAggregation, StringComparison.OrdinalIgnoreCase) == true)
            writer.WriteLine($"    observed time coverage: {metric.Coverage ?? "unknown"}");
    }
}
