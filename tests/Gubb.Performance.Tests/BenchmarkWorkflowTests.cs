using NUnit.Framework;

namespace Gubb.Performance.Tests;

[TestFixture]
public sealed class BenchmarkWorkflowTests
{
    [Test]
    public void ApplicationBenchmarkChoosesFreshOutputWhenPathIsOmitted()
    {
        using var files = new InputFiles();

        bool valid = PerformanceBenchmark.TryRead(
            ["--runner", files.Runner, "--app", files.App, "--case", "counter"],
            out PerformanceBenchmark.BenchmarkOptions? options,
            out string? error);

        Assert.That(valid, Is.True, error);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.OutputDirectory, Does.Contain(Path.Combine("artifacts", "performance", "benchmark-")));
        Assert.That(Directory.Exists(options.OutputDirectory), Is.False);
        Assert.That(File.Exists(options.OutputDirectory), Is.False);
    }

    [Test]
    public void WorkloadRouteKeepsFrameworkOptionsForTheExistingHarness()
    {
        bool valid = PerformanceWorkload.TryRead(
            ["--operation", "all", "--count", "40", "--warmup", "0", "--repeats", "3"],
            out PerformanceWorkload.WorkloadOptions? options,
            out string? error);

        Assert.That(valid, Is.True, error);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.Operation, Is.EqualTo("all"));
        Assert.That(options.Parameters, Is.EqualTo(new[] { "--count", "40", "--warmup", "0", "--repeats", "3" }));
        Assert.That(options.OutputPath, Is.Null);
    }

    [Test]
    public void WorkloadRouteAcceptsControlCaptureWithoutCallerEnvironmentSetup()
    {
        bool valid = PerformanceWorkload.TryRead(
            ["--operation", "capture", "--count", "8"],
            out PerformanceWorkload.WorkloadOptions? options,
            out string? error);

        Assert.That(valid, Is.True, error);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.Operation, Is.EqualTo("capture"));
        Assert.That(options.Parameters, Is.EqualTo(new[] { "--count", "8" }));
    }

    [TestCase("grid-scroll")]
    [TestCase("editor-edit")]
    [TestCase("editor-edit-wrapped")]
    [TestCase("css-paint")]
    [TestCase("svg-icon")]
    [TestCase("pointer-move")]
    public void WorkloadRouteAcceptsControlWorkloadsWithoutCallerEnvironmentSetup(string operation)
    {
        bool valid = PerformanceWorkload.TryRead(
            ["--operation", operation, "--count", "8", "--warmup", "1", "--repeats", "2"],
            out PerformanceWorkload.WorkloadOptions? options,
            out string? error);

        Assert.That(valid, Is.True, error);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.Operation, Is.EqualTo(operation));
        Assert.That(options.Parameters, Is.EqualTo(new[] { "--count", "8", "--warmup", "1", "--repeats", "2" }));
    }

    [Test]
    public void ConsoleSummaryKeepsCompletedMetricsAndFailureReasonWhenRunsAreMixed()
    {
        using var files = new SummaryFiles();
        File.WriteAllText(files.Input, """
            {
              "kind": "gubb-performance-benchmark",
              "schemaVersion": 1,
              "caseName": "counter",
              "detailed": false,
              "machine": { "name": "test", "os": "test", "runtime": ".NET 10" },
              "runs": [
                {
                  "phase": "repeat",
                  "repetition": 1,
                  "status": "complete",
                  "capture": {
                    "Complete": true,
                    "Settings": { "Detailed": false },
                    "ActualDurationSeconds": 1.25,
                    "Metrics": [
                      { "Name": "cpu-usage", "Value": 12.5, "Unit": "%", "Samples": 3, "Aggregation": "latest sample", "Status": "available" },
                      { "Name": "working-set", "Value": 128, "Unit": "MB", "Samples": 3, "Aggregation": "latest sample", "Status": "available" },
                      { "Name": "gc-heap-size-peak", "Value": 32, "Unit": "MB", "Samples": 3, "Aggregation": "peak", "Status": "available" },
                      { "Name": "alloc-rate", "Value": 240, "Unit": "B", "Samples": 3, "Aggregation": "sum of EventCounter increments", "Status": "available" }
                    ],
                    "Journey": {
                      "Case": "counter",
                      "DurationSeconds": 1.25,
                      "FrameCapture": {
                        "owner": "gubb-main-window",
                        "status": "complete",
                        "summary": { "SuccessfulHostDraws": 17, "RendererMetricsAvailable": false }
                      }
                    }
                  }
                },
                {
                  "phase": "repeat",
                  "repetition": 2,
                  "status": "incomplete",
                  "failure": "UiPilot assertion failed",
                  "capture": null
                }
              ]
            }
            """);

        using var output = new StringWriter();
        PerformanceResults.PrintSavedSummary(files.Input, output);

        Assert.That(output.ToString(), Does.Contain("Completed runs: 1/2"));
        Assert.That(output.ToString(), Does.Contain("EventPipe collection: light"));
        Assert.That(output.ToString(), Does.Contain("12.5 %"));
        Assert.That(output.ToString(), Does.Contain("128 MB"));
        Assert.That(output.ToString(), Does.Contain("working-set (latest sample): 128 MB (3 counter samples)"));
        Assert.That(output.ToString(), Does.Contain("32 MB"));
        Assert.That(output.ToString(), Does.Contain("observed allocation bytes: 240 B (3 observed increments)"));
        Assert.That(output.ToString(), Does.Contain("1.25 s"));
        Assert.That(output.ToString(), Does.Contain("journey duration: 1.25 s"));
        Assert.That(output.ToString(), Does.Not.Contain("working-set-last"));
        Assert.That(output.ToString(), Does.Contain("17 count"));
        Assert.That(output.ToString(), Does.Contain("UiPilot assertion failed"));
    }

    [Test]
    public void ConsoleSummaryLabelsDetailedAndMissingCollectionModes()
    {
        using var files = new SummaryFiles();

        File.WriteAllText(files.Input, """{"SchemaVersion":1,"Complete":true,"Settings":{"Detailed":true},"Metrics":[],"Journey":{}}""");
        using var detailedOutput = new StringWriter();
        PerformanceResults.PrintSavedSummary(files.Input, detailedOutput);
        Assert.That(detailedOutput.ToString(), Does.Contain("EventPipe collection: detailed"));

        File.WriteAllText(files.Input, """{"SchemaVersion":1,"Complete":true,"Metrics":[],"Journey":{}}""");
        using var unknownOutput = new StringWriter();
        PerformanceResults.PrintSavedSummary(files.Input, unknownOutput);
        Assert.That(unknownOutput.ToString(), Does.Contain("EventPipe collection: unknown"));
    }

    [Test]
    public void ConsoleRepeatedGroupLabelsMedianAndSummedMetricSamples()
    {
        using var files = new SummaryFiles();
        File.WriteAllText(files.Input, """
            {
              "kind": "gubb-performance-benchmark",
              "schemaVersion": 1,
              "caseName": "counter",
              "machine": { "name": "test", "os": "test", "runtime": ".NET 10" },
              "runs": [
                {
                  "phase": "repeat", "repetition": 1, "status": "complete", "appSha256": "app", "binaries": [], "receipt": { "Steps": [] },
                  "capture": {
                    "Complete": true,
                    "Settings": { "CaptureMode": "journey" },
                    "Metrics": [ { "Name": "alloc-rate", "Value": 100, "Unit": "B", "Samples": 2, "Aggregation": "sum of EventCounter increments", "Status": "available" } ],
                    "Journey": { "Case": "counter", "DurationSeconds": 1, "Window": { "host": "win32", "renderer": "gdi", "scale": 1, "contentWidth": 320, "contentHeight": 200, "pixelWidth": 320, "pixelHeight": 200 }, "FrameCapture": { "owner": "gubb-main-window", "status": "complete", "summary": { "SuccessfulHostDraws": 17, "RendererMetricsAvailable": false } } }
                  }
                },
                {
                  "phase": "repeat", "repetition": 2, "status": "complete", "appSha256": "app", "binaries": [], "receipt": { "Steps": [] },
                  "capture": {
                    "Complete": true,
                    "Settings": { "CaptureMode": "journey" },
                    "Metrics": [ { "Name": "alloc-rate", "Value": 300, "Unit": "B", "Samples": 5, "Aggregation": "sum of EventCounter increments", "Status": "available" } ],
                    "Journey": { "Case": "counter", "DurationSeconds": 3, "Window": { "host": "win32", "renderer": "gdi", "scale": 1, "contentWidth": 320, "contentHeight": 200, "pixelWidth": 320, "pixelHeight": 200 }, "FrameCapture": { "owner": "gubb-main-window", "status": "complete", "summary": { "SuccessfulHostDraws": 17, "RendererMetricsAvailable": false } } }
                  }
                }
              ]
            }
            """);

        using var output = new StringWriter();
        PerformanceResults.PrintSavedSummary(files.Input, output);

        Assert.That(output.ToString(), Does.Contain("repeat: 2/2 complete; median of available runs"));
        Assert.That(output.ToString(), Does.Contain("observed allocation bytes per run: 200 B (7 observed increments across runs)"));
        Assert.That(output.ToString(), Does.Contain("frame-successful-host-draws: 17 count"));
        Assert.That(output.ToString(), Does.Not.Contain("1 frame samples"));
    }

    [Test]
    public void FrameworkSummaryCountsAppliedWorkAcrossCompletedBatches()
    {
        using var files = new SummaryFiles();
        File.WriteAllText(files.Input, """
            {
              "Count": 12,
              "Warmup": 0,
              "Repeats": 3,
              "Build": { "MachineName": "test", "OperatingSystem": "test", "RuntimeVersion": "10", "ProcessArchitecture": "X64" },
              "Operations": [
                { "Name": "sample", "Description": "sample work", "Batches": [
                  { "Repeat": 1, "AppliedWork": 0, "ElapsedMilliseconds": null, "Result": null },
                  { "Repeat": 2, "AppliedWork": 5, "ElapsedMilliseconds": 1, "Result": "ok" },
                  { "Repeat": 3, "AppliedWork": 7, "ElapsedMilliseconds": 2, "Result": "ok" }
                ] }
              ]
            }
            """);

        using var output = new StringWriter();
        PerformanceResults.PrintSavedSummary(files.Input, output);

        Assert.That(output.ToString(), Does.Contain("sample: 12 completed operations across 2/3 batches"));
        Assert.That(output.ToString(), Does.Contain("median elapsed-ms: 1.5 ms (12 applied operations)"));
    }

    [Test]
    public void ConsoleUnavailableAllocationDoesNotPrintRateUnit()
    {
        using var files = new SummaryFiles();
        File.WriteAllText(files.Input, """
            {
              "SchemaVersion": 1,
              "Complete": true,
              "Settings": { "CaptureMode": "journey" },
              "Metrics": [ { "Name": "alloc-rate", "Value": null, "Unit": "B/sec", "Samples": 0, "Aggregation": "none", "Status": "unavailable" } ],
              "Journey": { "Case": "counter", "DurationSeconds": 1, "Window": {}, "FrameCapture": null }
            }
            """);

        using var output = new StringWriter();
        PerformanceResults.PrintSavedSummary(files.Input, output);

        Assert.That(output.ToString(), Does.Contain("observed allocation bytes: unavailable"));
        Assert.That(output.ToString(), Does.Not.Contain("B/sec"));
    }

    private sealed class SummaryFiles : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"gubb-performance-summary-{Guid.NewGuid():N}");

        public string Input { get; }

        public SummaryFiles()
        {
            Directory.CreateDirectory(_directory);
            Input = Path.Combine(_directory, "benchmark.json");
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class InputFiles : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"gubb-performance-input-{Guid.NewGuid():N}");

        public string Runner { get; }
        public string App { get; }

        public InputFiles()
        {
            Directory.CreateDirectory(_directory);
            Runner = Path.Combine(_directory, "runner.dll");
            App = Path.Combine(_directory, "application.exe");
            File.WriteAllText(Runner, "runner");
            File.WriteAllText(App, "application");
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }
}
