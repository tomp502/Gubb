using System.Text.Json;
using NUnit.Framework;

namespace Gubb.Performance.Tests;

[TestFixture]
public sealed class ComparisonTests
{
    [Test]
    public async Task Report_reads_saved_capture_without_runner_or_app_files()
    {
        string root = NewDirectory();
        try
        {
            string input = Path.Combine(root, "capture.json");
            string output = Path.Combine(root, "report");
            await File.WriteAllTextAsync(input, """
                {"SchemaVersion":1,"Complete":true,"ActualDurationSeconds":2,"Environment":{"OperatingSystem":"test","CollectorRuntime":".NET 10"},"Settings":{"Detailed":false},"Metrics":[{"Name":"alloc-rate","Value":0,"Unit":"B","Samples":3,"Aggregation":"sum","Status":"available"}],"GubbWork":{"Status":"available","PhaseEvents":1,"StylePassEvents":0,"Phases":[{"Phase":"layout","Count":1,"TotalSeconds":0.1,"MaximumSeconds":0.1,"MaximumDepth":1}],"Style":{}},"Journey":{"Case":"counter","FrameCapture":null}}
                """);

            int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            Assert.That(File.Exists(Path.Combine(output, "index.html")), Is.True);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement run = summary.RootElement.GetProperty("runs")[0];
            Assert.That(run.GetProperty("phaseEvents").GetInt32(), Is.EqualTo(1));
            Assert.That(run.GetProperty("metrics")[0].GetProperty("value").GetDouble(), Is.Zero);
            Assert.That(run.GetProperty("frame").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Compare_reads_two_saved_results_and_keeps_missing_values_unavailable()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            await File.WriteAllTextAsync(before, """{"SchemaVersion":1,"Complete":true,"ActualDurationSeconds":2,"Environment":{"OperatingSystem":"test","CollectorRuntime":".NET 10","CollectorArchitecture":"X64"},"Settings":{"Detailed":false,"CaptureMode":"journey"},"Tool":{"DiagnosticsClientAssemblyVersion":"1","TraceEventAssemblyVersion":"1"},"Metrics":[{"Name":"cpu-usage","Value":0,"Unit":"%","Samples":2,"Aggregation":"latest sample"}],"Journey":{"Case":"counter","Window":{"host":"win32","renderer":"gdi","scale":1,"contentWidth":320,"contentHeight":200},"FrameCapture":null}}""");
            await File.WriteAllTextAsync(after, """{"SchemaVersion":1,"Complete":true,"ActualDurationSeconds":2.5,"Environment":{"OperatingSystem":"test","CollectorRuntime":".NET 10","CollectorArchitecture":"X64"},"Settings":{"Detailed":false,"CaptureMode":"journey"},"Tool":{"DiagnosticsClientAssemblyVersion":"1","TraceEventAssemblyVersion":"1"},"Metrics":[{"Name":"cpu-usage","Value":2,"Unit":"%","Samples":4,"Aggregation":"latest sample"},{"Name":"working-set","Value":20,"Unit":"MB","Samples":4,"Aggregation":"latest sample"}],"Journey":{"Case":"counter","Window":{"host":"win32","renderer":"gdi","scale":1,"contentWidth":320,"contentHeight":200},"FrameCapture":null}}""");

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
            Assert.That(html, Does.Contain("After − before"));
            Assert.That(html, Does.Contain("unverified"));
            string json = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(json, Does.Contain("unavailable in one or both results"));
            Assert.That(json, Does.Contain("0.5"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Old_alternating_launch_options_are_rejected_without_creating_output()
    {
        string root = NewDirectory();
        try
        {
            string output = Path.Combine(root, "must-not-exist");
            int exitCode = await PerformanceResults.RunCommandAsync("benchmark",
                ["--runner", "missing-runner.dll", "--baseline", "old.exe", "--candidate", "new.exe", "--case", "counter", "--repetitions", "3", "--output", output]);
            Assert.That(exitCode, Is.EqualTo(2));
            Assert.That(Directory.Exists(output), Is.False);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Framework_batch_result_difference_suppresses_timing_deltas()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            const string common = "\"MachineName\":\"machine\",\"OperatingSystem\":\"test\",\"RuntimeVersion\":\"10\",\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[{\"Name\":\"layout\",\"Description\":\"layout test\",\"Batches\":[";
            await File.WriteAllTextAsync(before, "{\"Build\":{" + common.Replace("\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[", "\"ProcessArchitecture\":\"X64\",\"Configuration\":\"Release\"},\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[") + "{\"Repeat\":1,\"AppliedWork\":10,\"ElapsedMilliseconds\":2,\"ThreadAllocatedBytes\":100,\"ThreadAllocatedBytesPerOperation\":10,\"Result\":\"0,0,10,10\"}]}]}");
            await File.WriteAllTextAsync(after, "{\"Build\":{" + common.Replace("\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[", "\"ProcessArchitecture\":\"Arm64\",\"Configuration\":\"Debug\"},\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[") + "{\"Repeat\":1,\"AppliedWork\":10,\"ElapsedMilliseconds\":1,\"ThreadAllocatedBytes\":50,\"ThreadAllocatedBytesPerOperation\":5,\"Result\":\"1,0,10,10\"}]}]}");

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summary = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(summary, Does.Contain("checked outcomes differ for an overlapping batch"));
            Assert.That(summary, Does.Contain("process architectures differ"));
            Assert.That(summary, Does.Contain("build configurations differ"));
            Assert.That(summary, Does.Not.Contain("afterMinusBefore"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Framework_harness_hash_change_marks_unchanged_work_unverified_but_keeps_deltas()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            string framework = "\"MachineName\":\"machine\",\"OperatingSystem\":\"test\",\"ProcessorCount\":8,\"ProcessArchitecture\":\"X64\",\"RuntimeVersion\":\"10\",\"Configuration\":\"Release\"";
            await File.WriteAllTextAsync(before, "{\"Build\":{" + framework + ",\"HarnessAssemblySha256\":\"harness-a\",\"GubbAssemblySha256\":\"gubb-a\"},\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[{\"Name\":\"label\",\"Description\":\"label test\",\"Batches\":[{\"Repeat\":1,\"AppliedWork\":10,\"ElapsedMilliseconds\":2,\"ThreadAllocatedBytes\":100,\"ThreadAllocatedBytesPerOperation\":10,\"Result\":\"label-b\"}]}]}");
            await File.WriteAllTextAsync(after, "{\"Build\":{" + framework + ",\"HarnessAssemblySha256\":\"harness-b\",\"GubbAssemblySha256\":\"gubb-a\"},\"Count\":10,\"Warmup\":2,\"Repeats\":1,\"Operations\":[{\"Name\":\"label\",\"Description\":\"label test\",\"Batches\":[{\"Repeat\":1,\"AppliedWork\":10,\"ElapsedMilliseconds\":1,\"ThreadAllocatedBytes\":100,\"ThreadAllocatedBytesPerOperation\":10,\"Result\":\"label-b\"}]}]}");

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summary = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(summary, Does.Contain("unverified"));
            Assert.That(summary, Does.Contain("FrameworkOperations harness hashes differ"));
            Assert.That(summary, Does.Contain("\"afterMinusBefore\": -1"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Zero_frame_samples_are_unavailable_and_not_reported_as_zero_duration()
    {
        string root = NewDirectory();
        try
        {
            string input = Path.Combine(root, "capture.json");
            string output = Path.Combine(root, "report");
            await File.WriteAllTextAsync(input, """
                {"SchemaVersion":1,"Complete":true,"Environment":{"OperatingSystem":"test","CollectorRuntime":"10"},"Metrics":[],"Journey":{"Case":"counter","FrameCapture":{"status":"complete","summary":{"RendererMetricsAvailable":true,"RendererMetricsDraws":0,"DrawCommandsTotal":0,"PreparedGlyphQuadsTotal":0,"SuccessfulDrawGap":{"RecordedSamples":0,"OmittedSamples":3}}}}}
                """);

            int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summary = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(summary, Does.Contain("frame-draw-gap-p95"));
            Assert.That(summary, Does.Contain("frame-draw-commands"));
            Assert.That(summary, Does.Contain("unavailable"));
            Assert.That(summary, Does.Not.Contain("\"frame-draw-gap-p95\",\n          \"value\": 0"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Repetition_summary_uses_unit_and_aggregation_from_available_samples()
    {
        string root = NewDirectory();
        try
        {
            string input = Path.Combine(root, "benchmark.json");
            string output = Path.Combine(root, "report");
            await File.WriteAllTextAsync(input, """
                {"kind":"gubb-performance-benchmark","schemaVersion":1,"caseName":"counter","requestedRepetitions":2,"detailed":false,"machine":{"name":"machine","os":"test","runtime":"10"},"app":"sample.exe","runner":"runner.dll","arguments":[],"runnerSha256":"runner","runs":[
                 {"repetition":1,"phase":"first","status":"complete","appSha256":"app","binaries":[],"receipt":{"Steps":[]},"capture":{"Complete":true,"Environment":{"OperatingSystem":"test","CollectorRuntime":"10","CollectorArchitecture":"X64"},"Settings":{"Detailed":false},"Metrics":[{"Name":"alloc-rate","Value":null,"Unit":"B/sec","Samples":0,"Aggregation":"none","Status":"unavailable"}],"Journey":{"Case":"counter","Window":{"host":"win32","renderer":"gdi","scale":1,"contentWidth":320,"contentHeight":200,"pixelWidth":320,"pixelHeight":200}}}},
                 {"repetition":2,"phase":"repeat","status":"complete","appSha256":"app","binaries":[],"receipt":{"Steps":[]},"capture":{"Complete":true,"Environment":{"OperatingSystem":"test","CollectorRuntime":"10","CollectorArchitecture":"X64"},"Settings":{"Detailed":false},"Metrics":[{"Name":"alloc-rate","Value":12,"Unit":"B","Samples":2,"Aggregation":"sum of EventCounter increments","Status":"available"}],"Journey":{"Case":"counter","Window":{"host":"win32","renderer":"gdi","scale":1,"contentWidth":320,"contentHeight":200,"pixelWidth":320,"pixelHeight":200}}}}]}
                """);

            int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement allocation = summary.RootElement.GetProperty("runSummaries")[1].GetProperty("metrics").EnumerateArray()
                .First(metric => metric.GetProperty("name").GetString() == "alloc-rate");
            Assert.That(allocation.GetProperty("value").GetDouble(), Is.EqualTo(12));
            Assert.That(allocation.GetProperty("unit").GetString(), Is.EqualTo("B"));
            Assert.That(allocation.GetProperty("aggregation").GetString(), Is.EqualTo("sum of EventCounter increments"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Pixel_viewport_mismatch_excludes_capture_differences()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            await File.WriteAllTextAsync(before, CaptureWithPixelWidth(320));
            await File.WriteAllTextAsync(after, CaptureWithPixelWidth(640));

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summary = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(summary, Does.Contain("window geometry differs"));
            Assert.That(summary, Does.Not.Contain("afterMinusBefore"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Incompatible_units_are_not_displayed_as_a_numeric_comparison()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            string first = CaptureWithPixelWidth(320).Replace("\"Unit\":\"%\"", "\"Unit\":\"ms\"", StringComparison.Ordinal);
            string second = CaptureWithPixelWidth(320);
            await File.WriteAllTextAsync(before, first);
            await File.WriteAllTextAsync(after, second);

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summary = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(summary, Does.Contain("units or aggregation differ"));
            Assert.That(summary, Does.Contain("\"before\": null"));
            Assert.That(summary, Does.Contain("\"after\": null"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Framework_comparison_accepts_extra_batches_and_reports_median_range_trials_and_identity()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            await File.WriteAllTextAsync(before, FrameworkResult("2026-12-01T10:00:00Z", [
                (1, 10, 2d, "a"), (2, 10, 4d, "b"), (3, 10, 6d, "c")]));
            await File.WriteAllTextAsync(after, FrameworkResult("2026-12-02T10:00:00Z", [
                (1, 10, 3d, "a"), (2, 10, 5d, "b"), (3, 10, 7d, "c"), (4, 10, 9d, "d"), (5, 10, 11d, "e")]));

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement delta = summary.RootElement.GetProperty("groups")[0].GetProperty("deltas").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "elapsed-ms");
            Assert.That(delta.GetProperty("before").GetDouble(), Is.EqualTo(4));
            Assert.That(delta.GetProperty("after").GetDouble(), Is.EqualTo(7));
            Assert.That(delta.GetProperty("beforeMinimum").GetDouble(), Is.EqualTo(2));
            Assert.That(delta.GetProperty("afterMaximum").GetDouble(), Is.EqualTo(11));
            Assert.That(delta.GetProperty("beforeTrials").GetInt32(), Is.EqualTo(3));
            Assert.That(delta.GetProperty("afterTrials").GetInt32(), Is.EqualTo(5));
            Assert.That(delta.GetProperty("beforeSamples").GetDouble(), Is.EqualTo(30));
            Assert.That(delta.GetProperty("aggregation").GetString(), Is.EqualTo("batch elapsed time"));
            Assert.That(summary.RootElement.GetProperty("beforeIdentity").GetProperty("date").GetString(), Is.EqualTo("2026-12-01T10:00:00Z"));
            Assert.That(summary.RootElement.GetProperty("beforeIdentity").GetProperty("workload").GetString(), Does.Contain("layout: layout test"));
            string html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
            Assert.That(html, Does.Contain("Before identity"));
            Assert.That(html, Does.Contain("Trial count is shown separately"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Framework_comparison_rejects_changed_work_in_overlapping_batches_but_ignores_extra_outcomes()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            await File.WriteAllTextAsync(before, FrameworkResult(null, [(1, 10, 2d, "same"), (2, 10, 4d, "left-extra")]));
            await File.WriteAllTextAsync(after, FrameworkResult(null, [(1, 10, 1d, "changed"), (2, 10, 3d, "right-extra"), (3, 10, 5d, "new-extra")]));

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summary = await File.ReadAllTextAsync(Path.Combine(output, "summary.json"));
            Assert.That(summary, Does.Contain("checked outcomes differ for an overlapping batch"));
            Assert.That(summary, Does.Not.Contain("repetition counts differ"));
            Assert.That(summary, Does.Not.Contain("afterMinusBefore"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Journey_comparison_keeps_first_launch_separate_and_accepts_different_repeat_counts()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            await File.WriteAllTextAsync(before, BenchmarkResult(3));
            await File.WriteAllTextAsync(after, BenchmarkResult(5));

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement groups = summary.RootElement.GetProperty("groups");
            Assert.That(groups.GetArrayLength(), Is.EqualTo(2));
            Assert.That(groups[0].GetProperty("name").GetString(), Is.EqualTo("first"));
            Assert.That(groups[1].GetProperty("name").GetString(), Is.EqualTo("repeat"));
            Assert.That(groups[0].GetProperty("status").GetString(), Is.EqualTo("compared"));
            Assert.That(groups[1].GetProperty("status").GetString(), Is.EqualTo("compared"));
            JsonElement elapsed = groups[1].GetProperty("deltas").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "capture-duration");
            Assert.That(elapsed.GetProperty("beforeTrials").GetInt32(), Is.EqualTo(3));
            Assert.That(elapsed.GetProperty("afterTrials").GetInt32(), Is.EqualTo(5));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Journey_comparison_shows_a_missing_first_launch_group()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            await File.WriteAllTextAsync(before, BenchmarkResult(2));
            await File.WriteAllTextAsync(after, BenchmarkResult(2, includeFirst: false));

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement first = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "first");
            Assert.That(first.GetProperty("status").GetString(), Is.EqualTo("mismatch"));
            Assert.That(first.GetProperty("reasons").EnumerateArray().Any(reason => reason.GetString()!.Contains("phase is missing")), Is.True);
            Assert.That(first.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string FrameworkResult(string? date, (int Repeat, int Work, double Elapsed, string Result)[] batches)
    {
        string started = date is null ? "" : ",\"StartedUtc\":\"" + date + "\"";
        string serializedBatches = string.Join(",", batches.Select(batch =>
            "{\"Repeat\":" + batch.Repeat + ",\"AppliedWork\":" + batch.Work + ",\"ElapsedMilliseconds\":" + batch.Elapsed.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ",\"ThreadAllocatedBytes\":100,\"ThreadAllocatedBytesPerOperation\":10,\"Result\":\"" + batch.Result + "\"}"));
        return "{\"Build\":{\"MachineName\":\"machine\",\"OperatingSystem\":\"test\",\"RuntimeVersion\":\"10\",\"ProcessArchitecture\":\"X64\",\"Configuration\":\"Release\"" + started +
            "},\"Count\":10,\"Warmup\":2,\"Repeats\":" + batches.Length + ",\"Operations\":[{\"Name\":\"layout\",\"Description\":\"layout test\",\"Batches\":[" + serializedBatches + "]}]}";
    }

    private static string BenchmarkResult(int repeatCount, bool includeFirst = true)
    {
        var runs = new List<string>();
        if (includeFirst) runs.Add(BenchmarkRun(1, "first"));
        runs.AddRange(Enumerable.Range(1, repeatCount).Select(repetition => BenchmarkRun(repetition + 1, "repeat")));
        return "{\"kind\":\"gubb-performance-benchmark\",\"schemaVersion\":1,\"caseName\":\"counter\",\"createdAtUtc\":\"2026-12-01T10:00:00Z\",\"detailed\":false,\"machine\":{\"name\":\"machine\",\"os\":\"test\",\"runtime\":\"10\"},\"app\":\"sample.exe\",\"runner\":\"runner.dll\",\"arguments\":[],\"runs\":[" + string.Join(",", runs) + "]}";
    }

    private static string BenchmarkRun(int repetition, string phase) =>
        "{\"repetition\":" + repetition + ",\"phase\":\"" + phase + "\",\"status\":\"complete\",\"appSha256\":\"app\",\"binaries\":[],\"receipt\":{\"Steps\":[]},\"capture\":{\"Complete\":true,\"ActualDurationSeconds\":2,\"Environment\":{\"OperatingSystem\":\"test\",\"CollectorRuntime\":\"10\",\"CollectorArchitecture\":\"X64\"},\"Settings\":{\"Detailed\":false,\"CaptureMode\":\"journey\"},\"Tool\":{\"DiagnosticsClientAssemblyVersion\":\"1\",\"TraceEventAssemblyVersion\":\"1\"},\"Metrics\":[],\"Journey\":{\"Case\":\"counter\",\"Window\":{\"host\":\"win32\",\"renderer\":\"gdi\",\"scale\":1,\"contentWidth\":320,\"contentHeight\":200,\"pixelWidth\":320,\"pixelHeight\":200}}}}";

    private static string CaptureWithPixelWidth(int pixelWidth) =>
        "{\"SchemaVersion\":1,\"Complete\":true,\"Environment\":{\"OperatingSystem\":\"test\",\"CollectorRuntime\":\"10\"},\"Settings\":{\"CaptureMode\":\"journey\"},\"Metrics\":[{\"Name\":\"cpu-usage\",\"Value\":1,\"Unit\":\"%\",\"Samples\":1,\"Aggregation\":\"latest sample\"}],\"Journey\":{\"Case\":\"counter\",\"Window\":{\"host\":\"win32\",\"renderer\":\"gdi\",\"scale\":1,\"contentWidth\":320,\"contentHeight\":200,\"pixelWidth\":" + pixelWidth + ",\"pixelHeight\":200},\"FrameCapture\":null}}";

    private static string NewDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"gubb-performance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
