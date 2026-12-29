using System.Text.Json;
using System.Text.Json.Nodes;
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
    public async Task Compare_suppresses_differences_when_known_collection_modes_differ()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeCapture = JsonNode.Parse(CaptureWithPixelWidth(320))!.AsObject();
            beforeCapture["Settings"]!["Detailed"] = false;
            JsonObject afterCapture = JsonNode.Parse(CaptureWithPixelWidth(320))!.AsObject();
            afterCapture["Settings"]!["Detailed"] = true;
            await File.WriteAllTextAsync(before, beforeCapture.ToJsonString());
            await File.WriteAllTextAsync(after, afterCapture.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement group = summary.RootElement.GetProperty("groups")[0];
            Assert.That(group.GetProperty("reasons").ToString(), Does.Contain("diagnostic settings differ"));
            Assert.That(group.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Incomplete_journey_suppresses_process_allocation_but_keeps_frame_timing()
    {
        string root = NewDirectory();
        try
        {
            string input = Path.Combine(root, "capture.json");
            string output = Path.Combine(root, "report");
            JsonObject capture = JsonNode.Parse(CaptureWithPixelWidth(320))!.AsObject();
            capture["Journey"]!["Status"] = "incomplete";
            capture["Journey"]!["WorkloadFacts"] = new JsonObject { ["rows"] = "1024" };
            capture["Journey"]!["FrameCapture"] = new JsonObject
            {
                ["owner"] = "Application",
                ["status"] = "complete",
                ["processAllocatedBytes"] = 4096,
                ["summary"] = new JsonObject { ["Elapsed"] = "00:00:02.5000000", ["SuccessfulHostDraws"] = 10 }
            };
            await File.WriteAllTextAsync(input, capture.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement run = summary.RootElement.GetProperty("runs")[0];
            JsonElement processBytes = run.GetProperty("metrics").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "frame-process-allocated-bytes");
            JsonElement frameElapsed = run.GetProperty("metrics").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "frame-capture-elapsed");
            Assert.That(run.GetProperty("status").GetString(), Is.EqualTo("incomplete"));
            Assert.That(processBytes.GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(frameElapsed.GetProperty("value").GetDouble(), Is.EqualTo(2.5));
            Assert.That(run.GetProperty("frame").GetProperty("processAllocatedBytes").GetInt64(), Is.EqualTo(4096));
            using var console = new StringWriter();
            PerformanceResults.PrintSavedSummary(input, console);
            Assert.That(console.ToString(), Does.Contain("EventPipe collection: unknown"));
            Assert.That(console.ToString(), Does.Contain("rows=1024"));
            string html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
            Assert.That(html, Does.Contain("Recorded workload facts"));
            Assert.That(html, Does.Contain("EventPipe collection: unknown"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Comparison_uses_requested_or_actual_collection_mode_when_the_other_is_missing()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            foreach (JsonNode? run in beforeResult["runs"]!.AsArray())
                run!["capture"]!["Settings"]!.AsObject().Remove("Detailed");
            beforeResult["detailed"] = false;
            afterResult.Remove("detailed");
            foreach (JsonNode? run in afterResult["runs"]!.AsArray())
                run!["capture"]!["Settings"]!["Detailed"] = true;
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(repeat.GetProperty("reasons").GetArrayLength(), Is.EqualTo(1));
            Assert.That(repeat.GetProperty("reasons")[0].GetString(), Is.EqualTo("diagnostic settings differ"));
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Comparison_identity_reports_conflicting_collection_modes_across_runs()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            beforeResult["runs"]![0]!["capture"]!["Settings"]!["Detailed"] = true;
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement identity = summary.RootElement.GetProperty("beforeIdentity");
            Assert.That(identity.GetProperty("detailed").GetString(), Is.EqualTo("False"));
            Assert.That(identity.GetProperty("eventPipeCollection").GetString(), Is.EqualTo("varies between runs"));
            string html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
            Assert.That(html, Does.Contain("EventPipe collection: varies between runs"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Comparison_identity_marks_partial_collection_mode_evidence()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            beforeResult.Remove("detailed");
            afterResult.Remove("detailed");
            beforeResult["runs"]![1]!["capture"]!["Settings"]!.AsObject().Remove("Detailed");
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            Assert.That(summary.RootElement.GetProperty("beforeIdentity").GetProperty("eventPipeCollection").GetString(),
                Is.EqualTo("light (some runs unknown)"));
            Assert.That(string.Join("; ", summary.RootElement.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString())), Does.Contain("detailed capture setting is unknown"));
            string html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
            Assert.That(html, Does.Contain("EventPipe collection: light (some runs unknown)"));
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
            using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            string summary = report.RootElement.GetRawText();
            Assert.That(summary, Does.Contain("frame-draw-gap-p95"));
            Assert.That(summary, Does.Contain("frame-draw-commands"));
            Assert.That(summary, Does.Contain("unavailable"));
            Assert.That(summary, Does.Not.Contain("\"frame-draw-gap-p95\",\n          \"value\": 0"));
            Assert.That(report.RootElement.GetProperty("runs")[0].GetProperty("metrics").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "frame-capture-elapsed")
                .GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Process_allocation_metric_keeps_zero_separate_from_missing_and_invalid_values()
    {
        string root = NewDirectory();
        try
        {
            async Task<double?> ReadProcessBytes(string name, JsonObject saved)
            {
                string input = Path.Combine(root, name + ".json");
                string output = Path.Combine(root, name + "-report");
                await File.WriteAllTextAsync(input, saved.ToJsonString());
                int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);
                Assert.That(exitCode, Is.Zero);
                using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
                JsonElement metrics = summary.RootElement.GetProperty("runs")[0].GetProperty("metrics");
                JsonElement processBytes = metrics.EnumerateArray().Single(metric =>
                    metric.GetProperty("name").GetString() == "frame-process-allocated-bytes");
                Assert.That(metrics.EnumerateArray().Single(metric => metric.GetProperty("name").GetString() == "alloc-rate")
                    .GetProperty("value").GetDouble(), Is.EqualTo(123));
                return processBytes.GetProperty("value").ValueKind == JsonValueKind.Number
                    ? processBytes.GetProperty("value").GetDouble() : null;
            }

            JsonObject saved = JsonNode.Parse(BenchmarkResult(0))!.AsObject();
            JsonObject run = saved["runs"]!.AsArray()[0]!.AsObject();
            JsonObject capture = run["capture"]!.AsObject();
            JsonObject frame = capture["Journey"]!["FrameCapture"]!.AsObject();
            capture["Metrics"]!.AsArray().Add(new JsonObject
            {
                ["Name"] = "alloc-rate", ["Value"] = 123, ["Unit"] = "B", ["Samples"] = 2, ["Aggregation"] = "sum"
            });

            frame["processAllocatedBytes"] = 0;
            Assert.That(await ReadProcessBytes("zero", saved), Is.Zero);
            using (var console = new StringWriter())
            {
                string input = Path.Combine(root, "zero.json");
                PerformanceResults.PrintSavedSummary(input, console);
                Assert.That(console.ToString(), Does.Contain("estimated managed bytes allocated during frame capture: 0 B"));
            }

            frame.Remove("processAllocatedBytes");
            Assert.That(await ReadProcessBytes("missing", saved), Is.Null);
            frame["processAllocatedBytes"] = -1;
            Assert.That(await ReadProcessBytes("negative", saved), Is.Null);
            frame["processAllocatedBytes"] = 1.5;
            Assert.That(await ReadProcessBytes("fractional", saved), Is.Null);
            frame["processAllocatedBytes"] = JsonValue.Create(ulong.MaxValue);
            Assert.That(await ReadProcessBytes("out-of-range", saved), Is.Null);
            frame["processAllocatedBytes"] = 12;
            capture["Complete"] = false;
            Assert.That(await ReadProcessBytes("incomplete-capture", saved), Is.Null);
            capture["Complete"] = true;
            frame["status"] = "incomplete";
            Assert.That(await ReadProcessBytes("incomplete-frame", saved), Is.Null);

            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string comparison = Path.Combine(root, "comparison");
            JsonObject beforeCapture = JsonNode.Parse(BenchmarkResult(0))!.AsObject();
            JsonObject afterCapture = JsonNode.Parse(BenchmarkResult(0))!.AsObject();
            SetProcessAllocatedBytes(beforeCapture["runs"]!.AsArray()[0]!.AsObject(), 10);
            SetProcessAllocatedBytes(afterCapture["runs"]!.AsArray()[0]!.AsObject(), 20);
            await File.WriteAllTextAsync(before, beforeCapture.ToJsonString());
            await File.WriteAllTextAsync(after, afterCapture.ToJsonString());
            int compareExitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", comparison]);

            Assert.That(compareExitCode, Is.Zero);
            using JsonDocument comparisonSummary = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(comparison, "summary.json")));
            JsonElement allocationDelta = comparisonSummary.RootElement.GetProperty("groups")
                .EnumerateArray().SelectMany(group => group.GetProperty("deltas").EnumerateArray())
                .Single(metric => metric.GetProperty("name").GetString() == "frame-process-allocated-bytes");
            Assert.That(allocationDelta.GetProperty("afterMinusBefore").GetDouble(), Is.EqualTo(10));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Failed_benchmark_run_does_not_report_its_frame_process_allocation()
    {
        string root = NewDirectory();
        try
        {
            string input = Path.Combine(root, "failed-benchmark.json");
            string output = Path.Combine(root, "report");
            JsonObject benchmark = JsonNode.Parse(BenchmarkResult(0))!.AsObject();
            JsonObject run = benchmark["runs"]!.AsArray()[0]!.AsObject();
            run["status"] = "failed";
            SetProcessAllocatedBytes(run, 50);
            await File.WriteAllTextAsync(input, benchmark.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement metric = summary.RootElement.GetProperty("runs")[0].GetProperty("metrics")
                .EnumerateArray().Single(item => item.GetProperty("name").GetString() == "frame-process-allocated-bytes");
            Assert.That(metric.GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void SetProcessAllocatedBytes(JsonObject run, long bytes)
    {
        JsonObject frame = run["capture"]!["Journey"]!["FrameCapture"]!.AsObject();
        frame["status"] = "complete";
        frame["processAllocatedBytes"] = bytes;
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
    public async Task Repetition_summary_rejects_mixed_available_metric_semantics_within_a_phase()
    {
        string root = NewDirectory();
        try
        {
            string input = Path.Combine(root, "benchmark.json");
            string output = Path.Combine(root, "report");
            JsonObject result = JsonNode.Parse(BenchmarkResult(3))!.AsObject();
            double?[] values = [null, 8, 10];
            string[] units = ["unknown", "B", "ms"];
            string[] aggregations = ["none", "sum", "mean"];
            int[] samples = [0, 2, 3];
            JsonNode?[] repeatRuns = result["runs"]!.AsArray()
                .Where(run => run!["phase"]!.GetValue<string>() == "repeat").ToArray();
            for (int index = 0; index < repeatRuns.Length; index++)
            {
                repeatRuns[index]!["capture"]!["Metrics"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["Name"] = "sample",
                        ["Value"] = values[index],
                        ["Unit"] = units[index],
                        ["Samples"] = samples[index],
                        ["Aggregation"] = aggregations[index],
                        ["Status"] = values[index] is null ? "unavailable" : "available"
                    }
                };
            }
            await File.WriteAllTextAsync(input, result.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("report", [input, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("runSummaries").EnumerateArray()
                .Single(group => group.GetProperty("phase").GetString() == "repeat");
            JsonElement metric = repeat.GetProperty("metrics")[0];
            Assert.That(metric.GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(metric.GetProperty("status").GetString(), Is.EqualTo("units or aggregation vary"));
            Assert.That(metric.GetProperty("samples").GetDouble(), Is.EqualTo(5));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Comparison_reports_one_reason_when_manifest_and_journey_case_change_together()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            afterResult["caseName"] = "other-case";
            foreach (JsonNode? run in afterResult["runs"]!.AsArray())
                run!["capture"]!["Journey"]!["Case"] = "other-case";
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement reasons = summary.RootElement.GetProperty("groups")[0].GetProperty("reasons");
            Assert.That(reasons.EnumerateArray().Select(reason => reason.GetString()), Is.EquivalentTo(new[] { "case name differs" }));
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

    [Test]
    public async Task Allocation_comparison_needs_known_equal_per_run_coverage()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(3))!.AsObject();
            SetAllocationRates(beforeResult, [100, 120], [2.5, 2.5]);
            SetAllocationRates(afterResult, [140, 160, 180], [2.5, 2.5, 2.5]);
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            string summaryPath = Path.Combine(output, "summary.json");
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(summaryPath));
            JsonElement allocation = FindRepeatAllocation(summary.RootElement);
            Assert.That(allocation.GetProperty("before").GetDouble(), Is.EqualTo(110));
            Assert.That(allocation.GetProperty("after").GetDouble(), Is.EqualTo(160));
            Assert.That(allocation.GetProperty("afterMinusBefore").GetDouble(), Is.EqualTo(50));
            Assert.That(allocation.GetProperty("beforeTrials").GetInt32(), Is.EqualTo(2));
            Assert.That(allocation.GetProperty("afterTrials").GetInt32(), Is.EqualTo(3));
            string reportOutput = Path.Combine(root, "report");
            exitCode = await PerformanceResults.RunCommandAsync("report", [before, "--output", reportOutput]);
            Assert.That(exitCode, Is.Zero);
            using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(reportOutput, "summary.json")));
            JsonElement repeatSummary = report.RootElement.GetProperty("runSummaries").EnumerateArray()
                .Single(group => group.GetProperty("phase").GetString() == "repeat");
            JsonElement reportAllocation = repeatSummary.GetProperty("metrics").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "alloc-rate");
            Assert.That(reportAllocation.GetProperty("coverage").GetString(), Is.EqualTo("2.5 s per run"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(reportOutput, "index.html")), Does.Contain("observed time: 2.5 s per run"));

            SetAllocationRates(beforeResult, [100, 120], [2, 3]);
            SetAllocationRates(afterResult, [140, 160, 180], [2, 2, 2]);
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());
            string mixedOutput = Path.Combine(root, "mixed-comparison");
            exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", mixedOutput]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument mixedSummary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(mixedOutput, "summary.json")));
            JsonElement mixedAllocation = FindRepeatAllocation(mixedSummary.RootElement);
            Assert.That(mixedAllocation.GetProperty("afterMinusBefore").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(mixedAllocation.GetProperty("beforeCoverage").GetString(), Is.EqualTo("mixed (2–3 s per run)"));

            SetAllocationRates(beforeResult, [100, 120], [2.5, 2.5]);
            SetAllocationRates(afterResult, [140, 160, 180], [2.5, null, 2.5]);
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            string unknownOutput = Path.Combine(root, "unknown-comparison");
            exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", unknownOutput]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument unknownSummary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(unknownOutput, "summary.json")));
            JsonElement unknownAllocation = FindRepeatAllocation(unknownSummary.RootElement);
            Assert.That(unknownAllocation.GetProperty("before").GetDouble(), Is.EqualTo(110));
            Assert.That(unknownAllocation.GetProperty("after").GetDouble(), Is.EqualTo(160));
            Assert.That(unknownAllocation.GetProperty("afterMinusBefore").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(unknownAllocation.GetProperty("beforeTrials").GetInt32(), Is.EqualTo(2));
            Assert.That(unknownAllocation.GetProperty("afterTrials").GetInt32(), Is.EqualTo(3));
            Assert.That(unknownAllocation.GetProperty("afterCoverage").GetString(), Is.EqualTo("unknown"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(unknownOutput, "index.html")), Does.Contain("observed time: unknown"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Allocation_comparison_keeps_different_uniform_durations_separate_from_frame_allocation()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            SetAllocationRates(beforeResult, [120], [29]);
            SetAllocationRates(afterResult, [170], [30]);
            JsonArray beforeRuns = beforeResult["runs"]!.AsArray();
            JsonArray afterRuns = afterResult["runs"]!.AsArray();
            SetProcessAllocatedBytes(beforeRuns[1]!.AsObject(), 0);
            SetProcessAllocatedBytes(afterRuns[1]!.AsObject(), 50);
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            JsonElement allocation = repeat.GetProperty("deltas").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "alloc-rate");
            Assert.That(allocation.GetProperty("before").GetDouble(), Is.EqualTo(120));
            Assert.That(allocation.GetProperty("after").GetDouble(), Is.EqualTo(170));
            Assert.That(allocation.GetProperty("beforeSamples").GetDouble(), Is.EqualTo(2));
            Assert.That(allocation.GetProperty("afterSamples").GetDouble(), Is.EqualTo(2));
            Assert.That(allocation.GetProperty("beforeCoverage").GetString(), Is.EqualTo("29 s per run"));
            Assert.That(allocation.GetProperty("afterCoverage").GetString(), Is.EqualTo("30 s per run"));
            Assert.That(allocation.GetProperty("afterMinusBefore").ValueKind, Is.EqualTo(JsonValueKind.Null));

            JsonElement frameAllocation = repeat.GetProperty("deltas").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "frame-process-allocated-bytes");
            Assert.That(frameAllocation.GetProperty("before").GetDouble(), Is.Zero);
            Assert.That(frameAllocation.GetProperty("after").GetDouble(), Is.EqualTo(50));
            Assert.That(frameAllocation.GetProperty("afterMinusBefore").GetDouble(), Is.EqualTo(50));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Frame_elapsed_and_owner_are_reported_separately_from_other_durations()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string comparison = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            SetFrameElapsed(beforeResult["runs"]!.AsArray()[0]!.AsObject(), "00:00:02.5000000", "Application");
            SetFrameElapsed(afterResult["runs"]!.AsArray()[0]!.AsObject(), "00:00:04.0000000", "Application");
            SetFrameElapsed(beforeResult["runs"]!.AsArray()[1]!.AsObject(), "00:00:02.5000000", "Application");
            SetFrameElapsed(afterResult["runs"]!.AsArray()[1]!.AsObject(), "00:00:04.0000000", "Application");
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            using (var console = new StringWriter())
            {
                PerformanceResults.PrintSavedSummary(before, console);
                Assert.That(console.ToString(), Does.Contain("frame capture owner: Application"));
                Assert.That(console.ToString(), Does.Contain("frame capture elapsed: 2.5 s"));
                Assert.That(console.ToString(), Does.Contain("capture duration: 2 s"));
            }

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", comparison]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(comparison, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            JsonElement elapsed = repeat.GetProperty("deltas").EnumerateArray()
                .Single(metric => metric.GetProperty("name").GetString() == "frame-capture-elapsed");
            Assert.That(elapsed.GetProperty("afterMinusBefore").GetDouble(), Is.EqualTo(1.5));
            Assert.That(summary.RootElement.GetProperty("beforeIdentity").GetProperty("firstRunFrameCaptureElapsedSeconds").GetDouble(), Is.EqualTo(2.5));
            Assert.That(summary.RootElement.GetProperty("afterIdentity").GetProperty("firstRunFrameCaptureOwner").GetString(), Is.EqualTo("Application"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Sum_counter_comparison_requires_equal_coverage_for_each_counter()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            SetCounter(beforeResult["runs"]!.AsArray()[1]!.AsObject(), "gen-0-gc-count", 10, 2);
            SetCounter(afterResult["runs"]!.AsArray()[1]!.AsObject(), "gen-0-gc-count", 20, 3);
            SetCounter(beforeResult["runs"]!.AsArray()[1]!.AsObject(), "gen-1-gc-count", 1, 2);
            SetCounter(afterResult["runs"]!.AsArray()[1]!.AsObject(), "gen-1-gc-count", 2, 2);
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement deltas = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat").GetProperty("deltas");
            JsonElement unequal = deltas.EnumerateArray().Single(metric => metric.GetProperty("name").GetString() == "gen-0-gc-count");
            JsonElement equal = deltas.EnumerateArray().Single(metric => metric.GetProperty("name").GetString() == "gen-1-gc-count");
            Assert.That(unequal.GetProperty("beforeCoverage").GetString(), Is.EqualTo("2 s per run"));
            Assert.That(unequal.GetProperty("afterCoverage").GetString(), Is.EqualTo("3 s per run"));
            Assert.That(unequal.GetProperty("afterMinusBefore").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(equal.GetProperty("afterMinusBefore").GetDouble(), Is.EqualTo(1));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public Task Conflicting_journey_status_suppresses_comparison() =>
        AssertConflictSuppressesComparison(run => run["capture"]!["Journey"]!["Status"] = "incomplete");

    [Test]
    public Task Conflicting_capture_complete_suppresses_comparison() =>
        AssertConflictSuppressesComparison(run => run["capture"]!["Complete"] = false);

    [Test]
    public Task Conflicting_requested_and_actual_detailed_mode_suppresses_comparison() =>
        AssertConflictSuppressesComparison(run => run["capture"]!["Settings"]!["Detailed"] = true);

    private static async Task AssertConflictSuppressesComparison(Action<JsonObject> configureRun)
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            configureRun(beforeResult["runs"]![1]!.AsObject());
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(string.Join("; ", repeat.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("captures are incomplete"));
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void SetFrameElapsed(JsonObject run, string elapsed, string owner)
    {
        JsonObject frame = run["capture"]!["Journey"]!["FrameCapture"]!.AsObject();
        frame["owner"] = owner;
        frame["summary"] = new JsonObject
        {
            ["Elapsed"] = elapsed,
            ["SuccessfulHostDraws"] = 10,
            ["RendererMetricsAvailable"] = false
        };
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Journey_frame_owner_mismatch_in_any_repeat_suppresses_deltas(bool changeAfterSide)
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            foreach (JsonNode? run in beforeResult["runs"]!.AsArray()) SetJourneyFacts(run!.AsObject(), "Application", "1000");
            foreach (JsonNode? run in afterResult["runs"]!.AsArray()) SetJourneyFacts(run!.AsObject(), "Application", "1000");
            if (changeAfterSide) SetJourneyFacts(afterResult["runs"]!.AsArray()[2]!.AsObject(), "UiPilot.Runner", "1000");
            else SetJourneyFacts(beforeResult["runs"]!.AsArray()[2]!.AsObject(), "UiPilot.Runner", "1000");
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(string.Join("; ", repeat.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("frame capture owner differs"));
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Journey_workload_facts_compare_by_name_and_changed_values_suppress_deltas()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            foreach (JsonNode? run in beforeResult["runs"]!.AsArray()) SetJourneyFacts(run!.AsObject(), "Application", "1000");
            foreach (JsonNode? run in afterResult["runs"]!.AsArray())
            {
                SetJourneyFacts(run!.AsObject(), "Application", "2000");
                run["capture"]!["Journey"]!["WorkloadFacts"] = new JsonObject { ["mode"] = "virtual", ["rows"] = "2000<script>" };
            }
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(string.Join("; ", repeat.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("journey workload facts differ: rows"));
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
            string html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
            Assert.That(html, Does.Contain("2000&lt;script&gt;"));
            Assert.That(html, Does.Not.Contain("2000<script>"));
            Assert.That(html, Does.Contain("Recorded workload facts: mode=virtual; rows=1000"));
            Assert.That(html, Does.Contain("Recorded workload facts: mode=virtual; rows=2000&lt;script&gt;"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Frame_metrics_use_available_rows_when_a_complete_run_has_no_frame_summary()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            foreach (JsonNode? run in beforeResult["runs"]!.AsArray()) SetJourneyFacts(run!.AsObject(), "Application", "1000");
            foreach (JsonNode? run in afterResult["runs"]!.AsArray()) SetJourneyFacts(run!.AsObject(), "Application", "1000");
            SetFrameCapture(beforeResult["runs"]!.AsArray()[1]!.AsObject(), "not-ready", null);
            SetFrameCapture(beforeResult["runs"]!.AsArray()[2]!.AsObject(), "complete", 12);
            SetFrameCapture(afterResult["runs"]!.AsArray()[1]!.AsObject(), "complete", 14);
            SetFrameCapture(afterResult["runs"]!.AsArray()[2]!.AsObject(), "complete", 16);
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement metric = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat")
                .GetProperty("deltas").EnumerateArray()
                .Single(delta => delta.GetProperty("name").GetString() == "frame-successful-host-draws");
            Assert.That(metric.GetProperty("beforeTrials").GetInt32(), Is.EqualTo(1));
            Assert.That(metric.GetProperty("afterTrials").GetInt32(), Is.EqualTo(2));
            Assert.That(metric.GetProperty("beforeSamples").GetDouble(), Is.EqualTo(1));
            Assert.That(metric.GetProperty("afterSamples").GetDouble(), Is.EqualTo(2));
            JsonElement processMetric = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat")
                .GetProperty("deltas").EnumerateArray()
                .Single(delta => delta.GetProperty("name").GetString() == "cpu-usage");
            Assert.That(processMetric.GetProperty("afterMinusBefore").GetDouble(), Is.EqualTo(0));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Report_and_compare_reject_failed_receipt_and_inconsistent_repeat_app_hashes()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string comparison = Path.Combine(root, "comparison");
            string report = Path.Combine(root, "report");
            JsonObject changed = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            changed["runs"]!.AsArray()[0]!["receipt"]!["Outcome"] = "failed";
            changed["runs"]!.AsArray()[2]!["appSha256"] = "different-app";
            await File.WriteAllTextAsync(before, changed.ToJsonString());
            await File.WriteAllTextAsync(after, BenchmarkResult(2));

            int compareExit = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", comparison]);
            int reportExit = await PerformanceResults.RunCommandAsync("report", [before, "--output", report]);

            Assert.That(compareExit, Is.Zero);
            Assert.That(reportExit, Is.Zero);
            using JsonDocument compareSummary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(comparison, "summary.json")));
            JsonElement groups = compareSummary.RootElement.GetProperty("groups");
            JsonElement first = groups.EnumerateArray().Single(group => group.GetProperty("name").GetString() == "first");
            JsonElement repeat = groups.EnumerateArray().Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(string.Join("; ", first.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("receipt actions failed"));
            Assert.That(string.Join("; ", repeat.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("application binary changed"));
            Assert.That(first.GetProperty("deltas").GetArrayLength(), Is.Zero);
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
            using JsonDocument reportSummary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(report, "summary.json")));
            Assert.That(reportSummary.RootElement.GetProperty("runSummaries")[0].GetProperty("status").GetString(), Does.Contain("not pooled"));
            Assert.That(reportSummary.RootElement.GetProperty("runSummaries")[1].GetProperty("status").GetString(), Does.Contain("not pooled"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Journey_receipts_compare_measured_actions_and_keep_intentional_screenshots()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string matchingOutput = Path.Combine(root, "matching");
            string changedOutput = Path.Combine(root, "changed");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(2))!.AsObject();
            foreach (JsonNode? run in beforeResult["runs"]!.AsArray())
            {
                SetJourneyFacts(run!.AsObject(), "Application", "1000");
                SetReceiptWork(run.AsObject(), "increment", includeRetry: true, successfulPolls: 3, includeScreenshot: false, boundaries: true);
            }
            foreach (JsonNode? run in afterResult["runs"]!.AsArray())
            {
                SetJourneyFacts(run!.AsObject(), "Application", "1000");
                SetReceiptWork(run.AsObject(), "increment", includeRetry: false, successfulPolls: 1, includeScreenshot: false, boundaries: true);
                JsonArray steps = run["receipt"]!["Steps"]!.AsArray();
                steps.Insert(0, new JsonObject { ["Action"] = "open setup dialog", ["Status"] = "complete" });
                steps.Add(new JsonObject
                {
                    ["Action"] = "read text state",
                    ["Status"] = "ok",
                    ["ElementFocused"] = false
                });
            }
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int matchingExit = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", matchingOutput]);
            Assert.That(matchingExit, Is.Zero);
            using (JsonDocument matching = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(matchingOutput, "summary.json"))))
            {
                JsonElement repeat = matching.RootElement.GetProperty("groups").EnumerateArray()
                    .Single(group => group.GetProperty("name").GetString() == "repeat");
                Assert.That(repeat.GetProperty("status").GetString(), Is.EqualTo("compared"));
                Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.GreaterThan(0));
            }

            SetReceiptWork(afterResult["runs"]!.AsArray()[2]!.AsObject(), "increment", includeRetry: false, successfulPolls: 1, includeScreenshot: true, boundaries: true);
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());
            int changedExit = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", changedOutput]);
            Assert.That(changedExit, Is.Zero);
            using JsonDocument changed = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(changedOutput, "summary.json")));
            JsonElement changedRepeat = changed.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(string.Join("; ", changedRepeat.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("recorded UiPilot actions or outcomes differ"));
            Assert.That(changedRepeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Journey_comparison_distinguishes_opposite_wheel_directions_with_equal_event_counts()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            foreach (JsonNode? run in beforeResult["runs"]!.AsArray()) SetWheelReceipt(run!.AsObject(), -1);
            foreach (JsonNode? run in afterResult["runs"]!.AsArray()) SetWheelReceipt(run!.AsObject(), 1);
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(string.Join("; ", repeat.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString())),
                Does.Contain("recorded UiPilot actions or outcomes differ"));
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Missing_measured_wheel_fields_and_unavailable_workload_facts_warn_without_hiding_deltas()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            foreach (JsonNode? runNode in beforeResult["runs"]!.AsArray()
                .Concat(afterResult["runs"]!.AsArray()))
            {
                JsonObject run = runNode!.AsObject();
                SetJourneyFacts(run, "Application", "1000");
                run["capture"]!["Journey"]!["WorkloadFacts"]!["rows"] = "unavailable";
                SetWheelReceipt(run, null, includeAxis: false);
                run["receipt"]!["Steps"]![1]!["Action"] = "horizontal wheel DataGrid cell";
            }
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            string warnings = string.Join("; ", summary.RootElement.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString()));
            Assert.That(warnings, Does.Contain("wheel input is unverified"));
            Assert.That(warnings, Does.Contain("workload facts are missing or explicitly unavailable"));
            JsonElement repeat = summary.RootElement.GetProperty("groups").EnumerateArray()
                .Single(group => group.GetProperty("name").GetString() == "repeat");
            Assert.That(repeat.GetProperty("status").GetString(), Is.EqualTo("unverified"));
            Assert.That(repeat.GetProperty("deltas").GetArrayLength(), Is.GreaterThan(0));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Wheel_steps_outside_measurement_boundaries_do_not_warn()
    {
        string root = NewDirectory();
        try
        {
            string before = Path.Combine(root, "before.json");
            string after = Path.Combine(root, "after.json");
            string output = Path.Combine(root, "comparison");
            JsonObject beforeResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            JsonObject afterResult = JsonNode.Parse(BenchmarkResult(1))!.AsObject();
            foreach (JsonNode? runNode in beforeResult["runs"]!.AsArray()
                .Concat(afterResult["runs"]!.AsArray()))
            {
                JsonArray steps = runNode!["receipt"]!["Steps"]!.AsArray();
                SetWheelReceipt(runNode.AsObject(), 1);
                steps.Insert(0, new JsonObject { ["Action"] = "wheel" });
                steps.Add(new JsonObject { ["Action"] = "wheel" });
            }
            await File.WriteAllTextAsync(before, beforeResult.ToJsonString());
            await File.WriteAllTextAsync(after, afterResult.ToJsonString());

            int exitCode = await PerformanceResults.RunCommandAsync("compare", [before, after, "--output", output]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "summary.json")));
            Assert.That(string.Join("; ", summary.RootElement.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString())), Does.Not.Contain("wheel input is unverified"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void SetWheelReceipt(JsonObject run, long? detents, bool includeAxis = true)
    {
        JsonArray steps = run["receipt"]!["Steps"]!.AsArray();
        var wheel = new JsonObject
        {
            ["Action"] = "wheel",
            ["Status"] = "complete",
            ["AttemptedInputEvents"] = 1,
            ["InsertedInputEvents"] = 1
        };
        if (includeAxis) wheel["WheelAxis"] = "vertical";
        if (detents is not null) wheel["WheelDetents"] = detents.Value;
        steps.Insert(1, wheel);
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

    private static void SetJourneyFacts(JsonObject run, string frameOwner, string rows)
    {
        JsonObject journey = run["capture"]!["Journey"]!.AsObject();
        journey["FrameCapture"] = new JsonObject { ["owner"] = frameOwner, ["status"] = "complete" };
        journey["WorkloadFacts"] = new JsonObject { ["rows"] = rows, ["mode"] = "virtual" };
    }

    private static void SetReceiptWork(JsonObject run, string locator, bool includeRetry, int successfulPolls, bool includeScreenshot, bool boundaries)
    {
        var steps = new JsonArray();
        if (boundaries) steps.Add(new JsonObject { ["Action"] = "begin renderer frame capture", ["Phase"] = "complete", ["Status"] = "not-ready" });
        if (includeRetry)
            steps.Add(new JsonObject { ["Action"] = "read exact control state", ["Locator"] = "price", ["Status"] = "not-ready", ["AttemptedInputEvents"] = 0, ["InsertedInputEvents"] = 0, ["ObservedText"] = "100" });
        for (int poll = 0; poll < successfulPolls; poll++)
            steps.Add(new JsonObject { ["Action"] = "read exact control state", ["Locator"] = "price", ["Status"] = "ok", ["AttemptedInputEvents"] = 0, ["InsertedInputEvents"] = 0, ["ObservedText"] = "100" });
        steps.Add(new JsonObject { ["Action"] = "click", ["Locator"] = locator, ["Phase"] = "complete", ["Status"] = "complete", ["AttemptedInputEvents"] = 2, ["InsertedInputEvents"] = 2 });
        steps.Add(new JsonObject { ["Action"] = "expect text", ["Locator"] = "count", ["Phase"] = "complete", ["Status"] = "complete", ["ExpectedText"] = "1", ["ObservedText"] = "1" });
        if (includeScreenshot) steps.Add(new JsonObject { ["Action"] = "capture main window screenshot", ["Phase"] = "complete", ["Status"] = "complete" });
        if (boundaries) steps.Add(new JsonObject { ["Action"] = "end renderer frame capture", ["Phase"] = "complete", ["Status"] = "complete" });
        run["receipt"] = new JsonObject { ["Outcome"] = "succeeded", ["Steps"] = steps };
    }

    private static void SetFrameCapture(JsonObject run, string status, int? successfulHostDraws)
    {
        JsonObject frame = run["capture"]!["Journey"]!["FrameCapture"]!.AsObject();
        frame["status"] = status;
        frame["summary"] = successfulHostDraws is null
            ? null
            : new JsonObject { ["SuccessfulHostDraws"] = successfulHostDraws, ["RendererMetricsAvailable"] = false };
    }

    private static string BenchmarkRun(int repetition, string phase) =>
        "{\"repetition\":" + repetition + ",\"phase\":\"" + phase + "\",\"status\":\"complete\",\"appSha256\":\"app\",\"binaries\":[],\"receipt\":{\"Outcome\":\"succeeded\",\"Steps\":[{\"Action\":\"begin renderer frame capture\",\"Phase\":\"complete\",\"Status\":\"not-ready\"},{\"Action\":\"end renderer frame capture\",\"Phase\":\"complete\",\"Status\":\"complete\"}]},\"capture\":{\"Complete\":true,\"ActualDurationSeconds\":2,\"Environment\":{\"OperatingSystem\":\"test\",\"CollectorRuntime\":\"10\",\"CollectorArchitecture\":\"X64\"},\"Settings\":{\"Detailed\":false,\"CaptureMode\":\"journey\"},\"Tool\":{\"DiagnosticsClientAssemblyVersion\":\"1\",\"TraceEventAssemblyVersion\":\"1\"},\"Metrics\":[{\"Name\":\"cpu-usage\",\"Value\":10,\"Unit\":\"%\",\"Samples\":2,\"Aggregation\":\"latest sample\"}],\"Journey\":{\"Case\":\"counter\",\"FrameCapture\":{\"owner\":\"UiPilot.Runner\",\"status\":\"complete\",\"summary\":{}},\"Window\":{\"host\":\"win32\",\"renderer\":\"gdi\",\"scale\":1,\"contentWidth\":320,\"contentHeight\":200,\"pixelWidth\":320,\"pixelHeight\":200}}}}";

    private static void SetAllocationRates(JsonObject result, double[] values, double?[] coverage)
    {
        JsonNode?[] repeats = result["runs"]!.AsArray()
            .Where(run => run!["phase"]!.GetValue<string>() == "repeat").ToArray();
        Assert.That(repeats.Length, Is.EqualTo(values.Length));
        for (int index = 0; index < repeats.Length; index++)
        {
            repeats[index]!["capture"]!["Metrics"] = new JsonArray
            {
                new JsonObject
                {
                    ["Name"] = "alloc-rate",
                    ["Value"] = values[index],
                    ["Unit"] = "B",
                    ["Samples"] = 2,
                    ["Aggregation"] = "sum of EventCounter increments",
                    ["Status"] = "available",
                    ["ObservedSeconds"] = coverage[index]
                }
            };
        }
    }

    private static void SetCounter(JsonObject run, string name, double value, double coverage)
    {
        JsonArray metrics = run["capture"]!["Metrics"]!.AsArray();
        JsonObject? metric = metrics.OfType<JsonObject>().FirstOrDefault(item => item["Name"]?.GetValue<string>() == name);
        metric ??= new JsonObject
        {
            ["Name"] = name,
            ["Unit"] = "count",
            ["Samples"] = 2,
            ["Aggregation"] = CaptureMetrics.SumIncrementAggregation,
            ["Status"] = "available"
        };
        if (!metrics.Contains(metric)) metrics.Add(metric);
        metric["Value"] = value;
        metric["ObservedSeconds"] = coverage;
    }

    private static JsonElement FindRepeatAllocation(JsonElement summary) => summary.GetProperty("groups").EnumerateArray()
        .Single(group => group.GetProperty("name").GetString() == "repeat")
        .GetProperty("deltas").EnumerateArray().Single(metric => metric.GetProperty("name").GetString() == "alloc-rate");
    private static string CaptureWithPixelWidth(int pixelWidth) =>
        "{\"SchemaVersion\":1,\"Complete\":true,\"Environment\":{\"OperatingSystem\":\"test\",\"CollectorRuntime\":\"10\"},\"Settings\":{\"CaptureMode\":\"journey\"},\"Metrics\":[{\"Name\":\"cpu-usage\",\"Value\":1,\"Unit\":\"%\",\"Samples\":1,\"Aggregation\":\"latest sample\"}],\"Journey\":{\"Case\":\"counter\",\"Window\":{\"host\":\"win32\",\"renderer\":\"gdi\",\"scale\":1,\"contentWidth\":320,\"contentHeight\":200,\"pixelWidth\":" + pixelWidth + ",\"pixelHeight\":200},\"FrameCapture\":null}}";

    private static string NewDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"gubb-performance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
