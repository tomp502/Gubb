using System.Text.Json;
using NUnit.Framework;

namespace Gubb.Performance.Tests;

[TestFixture]
public sealed class CaptureJourneyTests
{
    [Test]
    public async Task JourneyCaptureRecordsWindowFrameAndActionBoundaries()
    {
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-journey-{Guid.NewGuid():N}.json");
        JsonElement window = JsonSerializer.SerializeToElement(new { id = "main", host = "Wayland", renderer = "Vulkan" });
        JsonElement frameCapture = JsonSerializer.SerializeToElement(new
        {
            status = "complete",
            owner = "UiPilot.Runner",
            summary = new { frameCount = 4 }
        });

        try
        {
            var options = new CaptureOptions(Environment.ProcessId, TimeSpan.Zero, outputPath, Detailed: false);
            CaptureOutcome outcome = await PerformanceCapture.CaptureJourneyAsync(options, "counter", window,
                _ => Task.FromResult(frameCapture), CancellationToken.None,
                () => new Dictionary<string, string> { ["rows"] = "64", ["mode"] = "bounded FIFO inbox" });

            Assert.That(outcome.Complete, Is.True);
            using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(outputPath));
            JsonElement root = report.RootElement;
            JsonElement journey = root.GetProperty("Journey");
            Assert.That(root.GetProperty("Settings").GetProperty("CaptureMode").GetString(), Is.EqualTo("journey"));
            Assert.That(root.GetProperty("Settings").GetProperty("Detailed").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("Settings").GetProperty("Counters").GetString(), Does.StartWith("System.Runtime"));
            Assert.That(root.GetProperty("Settings").GetProperty("DetailedProviders").GetArrayLength(), Is.Zero);
            Assert.That(root.GetProperty("TraceFile").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(root.GetProperty("RequestedDurationSeconds").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(journey.GetProperty("Case").GetString(), Is.EqualTo("counter"));
            Assert.That(journey.GetProperty("Status").GetString(), Is.EqualTo("complete"));
            Assert.That(journey.GetProperty("Window").GetProperty("id").GetString(), Is.EqualTo("main"));
            Assert.That(journey.GetProperty("FrameCapture").GetProperty("summary").GetProperty("frameCount").GetInt32(), Is.EqualTo(4));
            Assert.That(journey.GetProperty("WorkloadFacts").GetProperty("rows").GetString(), Is.EqualTo("64"));
            Assert.That(journey.GetProperty("WorkloadFacts").GetProperty("mode").GetString(), Is.EqualTo("bounded FIFO inbox"));
            Assert.That(journey.GetProperty("DurationSeconds").GetDouble(), Is.GreaterThanOrEqualTo(0));
            Assert.That(DateTimeOffset.Parse(journey.GetProperty("EndedAtUtc").GetString()!),
                Is.GreaterThanOrEqualTo(DateTimeOffset.Parse(journey.GetProperty("StartedAtUtc").GetString()!)));
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Test]
    public async Task SavedReportShowsCurrentJourneyFrameAndInitialGeometry()
    {
        string inputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-saved-{Guid.NewGuid():N}.json");
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-report-{Guid.NewGuid():N}");
        const string capture = """{"SchemaVersion":1,"Complete":true,"ActualDurationSeconds":8.5,"Settings":{"CaptureMode":"journey"},"Metrics":[],"Journey":{"Case":"counter","DurationSeconds":1.25,"StartedAtUtc":"2025-01-01T00:00:00Z","EndedAtUtc":"2025-01-01T00:00:02.5Z","Window":{"host":"Win32","renderer":"GDI","scale":1,"contentWidth":320,"contentHeight":200,"pixelWidth":640,"pixelHeight":400},"FrameCapture":{"owner":"Application","status":"incomplete","reason":"capture stopped early","summary":{"Elapsed":"00:00:00.125"}}}}""";

        try
        {
            await File.WriteAllTextAsync(inputPath, capture);
            int exitCode = await PerformanceResults.RunCommandAsync("report", [inputPath, "--output", outputPath]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(outputPath, "summary.json")));
            JsonElement metrics = summary.RootElement.GetProperty("runs")[0].GetProperty("metrics");
            JsonElement journeyDuration = metrics.EnumerateArray().Single(metric =>
                metric.GetProperty("name").GetString() == "journey-duration");
            JsonElement captureDuration = metrics.EnumerateArray().Single(metric =>
                metric.GetProperty("name").GetString() == "capture-duration");

            Assert.That(journeyDuration.GetProperty("value").GetDouble(), Is.EqualTo(1.25));
            Assert.That(journeyDuration.GetProperty("aggregation").GetString(), Is.EqualTo("monotonic elapsed"));
            Assert.That(journeyDuration.GetProperty("status").GetString(), Is.EqualTo("available"));
            Assert.That(captureDuration.GetProperty("value").GetDouble(), Is.EqualTo(8.5));
            string html = await File.ReadAllTextAsync(Path.Combine(outputPath, "index.html"));
            Assert.That(html, Does.Contain("initial logical window:"));
            Assert.That(html, Does.Contain("initial logical window: 320"));
            Assert.That(html, Does.Contain("× 200"));
            Assert.That(html, Does.Contain("initial pixel window: 640 px × 400 px"));
            Assert.That(html, Does.Contain("EventPipe capture duration: 8.5 s"));
            Assert.That(html, Does.Contain("UiPilot journey duration: 1.25 s"));
            Assert.That(html, Does.Contain("Frame capture owner: Application; status: incomplete; elapsed: 00:00:00.125; incomplete reason: capture stopped early"));
            Assert.That(html, Does.Not.Contain("wall-clock timestamp estimate"));
        }
        finally
        {
            File.Delete(inputPath);
            if (Directory.Exists(outputPath))
                Directory.Delete(outputPath, recursive: true);
        }
    }

    [Test]
    public async Task SavedReportPrefersMonotonicJourneyDuration()
    {
        string inputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-monotonic-{Guid.NewGuid():N}.json");
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-monotonic-report-{Guid.NewGuid():N}");
        const string capture = """{"SchemaVersion":1,"Complete":true,"ActualDurationSeconds":8.5,"Settings":{"CaptureMode":"journey"},"Metrics":[],"Journey":{"Case":"counter","StartedAtUtc":"2025-01-01T00:00:00Z","EndedAtUtc":"2025-01-01T00:00:02.5Z","Window":{},"FrameCapture":null,"DurationSeconds":1.25}}""";

        try
        {
            await File.WriteAllTextAsync(inputPath, capture);
            int exitCode = await PerformanceResults.RunCommandAsync("report", [inputPath, "--output", outputPath]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(outputPath, "summary.json")));
            JsonElement journeyDuration = summary.RootElement.GetProperty("runs")[0].GetProperty("metrics")
                .EnumerateArray().Single(metric => metric.GetProperty("name").GetString() == "journey-duration");

            Assert.That(journeyDuration.GetProperty("value").GetDouble(), Is.EqualTo(1.25));
            Assert.That(journeyDuration.GetProperty("aggregation").GetString(), Is.EqualTo("monotonic elapsed"));
        }
        finally
        {
            File.Delete(inputPath);
            if (Directory.Exists(outputPath))
                Directory.Delete(outputPath, recursive: true);
        }
    }

    [Test]
    public async Task SavedReportLeavesMissingJourneyDurationUnavailableDespiteTimestamps()
    {
        string inputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-missing-duration-{Guid.NewGuid():N}.json");
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-missing-duration-report-{Guid.NewGuid():N}");
        const string capture = """{"SchemaVersion":1,"Complete":true,"ActualDurationSeconds":8.5,"Settings":{"CaptureMode":"journey"},"Metrics":[],"Journey":{"Case":"counter","StartedAtUtc":"2025-01-01T00:00:00Z","EndedAtUtc":"2025-01-01T00:00:02.5Z","Window":{},"FrameCapture":null}}""";

        try
        {
            await File.WriteAllTextAsync(inputPath, capture);
            int exitCode = await PerformanceResults.RunCommandAsync("report", [inputPath, "--output", outputPath]);

            Assert.That(exitCode, Is.Zero);
            using JsonDocument summary = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(outputPath, "summary.json")));
            JsonElement journeyDuration = summary.RootElement.GetProperty("runs")[0].GetProperty("metrics")
                .EnumerateArray().Single(metric => metric.GetProperty("name").GetString() == "journey-duration");
            Assert.That(journeyDuration.GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(journeyDuration.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
        }
        finally
        {
            File.Delete(inputPath);
            if (Directory.Exists(outputPath))
                Directory.Delete(outputPath, recursive: true);
        }
    }

    [Test]
    public async Task FailedJourneyWritesIncompleteReportAndRethrowsActionError()
    {
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-failed-journey-{Guid.NewGuid():N}.json");
        JsonElement window = JsonSerializer.SerializeToElement(new { id = "main", host = "Win32", renderer = "GDI" });
        var options = new CaptureOptions(Environment.ProcessId, TimeSpan.Zero, outputPath, Detailed: false);

        try
        {
            InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await PerformanceCapture.CaptureJourneyAsync(options, "counter", window,
                    _ => Task.FromException<JsonElement>(new InvalidOperationException("counter assertion failed")),
                    CancellationToken.None));

            Assert.That(error!.Message, Is.EqualTo("counter assertion failed"));
            using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(outputPath));
            Assert.That(report.RootElement.GetProperty("Complete").GetBoolean(), Is.False);
            JsonElement journey = report.RootElement.GetProperty("Journey");
            Assert.That(journey.GetProperty("Status").GetString(), Is.EqualTo("incomplete"));
            Assert.That(journey.GetProperty("Error").GetString(), Is.EqualTo("counter assertion failed"));
            Assert.That(journey.TryGetProperty("WorkloadFacts", out _), Is.False);
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Test]
    public async Task WorkloadFactsFailureWritesIncompleteCapture()
    {
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-invalid-facts-{Guid.NewGuid():N}.json");
        JsonElement window = JsonSerializer.SerializeToElement(new { id = "main", host = "Win32", renderer = "GDI" });
        var options = new CaptureOptions(Environment.ProcessId, TimeSpan.Zero, outputPath, Detailed: false);

        try
        {
            CaptureOutcome outcome = await PerformanceCapture.CaptureJourneyAsync(options, "counter", window,
                _ => Task.FromResult(JsonSerializer.SerializeToElement(new { status = "complete" })),
                CancellationToken.None,
                () => throw new InvalidDataException("the completed receipt had an invalid feed counts line."));

            Assert.That(outcome.Complete, Is.False);
            using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(outputPath));
            Assert.That(report.RootElement.GetProperty("Complete").GetBoolean(), Is.False);
            Assert.That(report.RootElement.GetProperty("IncompleteReason").GetString(),
                Is.EqualTo("the completed receipt had an invalid feed counts line."));
            JsonElement journey = report.RootElement.GetProperty("Journey");
            Assert.That(journey.GetProperty("Status").GetString(), Is.EqualTo("incomplete"));
            Assert.That(journey.GetProperty("Error").GetString(),
                Is.EqualTo("the completed receipt had an invalid feed counts line."));
            Assert.That(journey.TryGetProperty("WorkloadFacts", out _), Is.False);
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Test]
    public async Task CallerCancellationWritesIncompleteReportAndReleasesCaptureForNextJourney()
    {
        string cancelledOutputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-cancelled-journey-{Guid.NewGuid():N}.json");
        string nextOutputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-next-journey-{Guid.NewGuid():N}.json");
        JsonElement window = JsonSerializer.SerializeToElement(new { id = "main", host = "Win32", renderer = "GDI" });
        using var cancellation = new CancellationTokenSource();
        bool cancellationReachedWorkload = false;

        try
        {
            var cancelledOptions = new CaptureOptions(Environment.ProcessId, TimeSpan.Zero,
                cancelledOutputPath, Detailed: false);
            OperationCanceledException? error = await Assert.CatchAsync<OperationCanceledException>(async () =>
                await PerformanceCapture.CaptureJourneyAsync(cancelledOptions, "counter", window, token =>
                {
                    cancellation.Cancel();
                    cancellationReachedWorkload = token.IsCancellationRequested;
                    return Task.FromCanceled<JsonElement>(token);
                }, cancellation.Token));

            Assert.That(error, Is.Not.Null);
            Assert.That(cancellationReachedWorkload, Is.True);
            using (JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(cancelledOutputPath)))
            {
                Assert.That(report.RootElement.GetProperty("Complete").GetBoolean(), Is.False);
                Assert.That(report.RootElement.GetProperty("IncompleteReason").GetString(), Is.EqualTo("cancelled"));
            }

            var nextOptions = new CaptureOptions(Environment.ProcessId, TimeSpan.Zero, nextOutputPath, Detailed: false);
            CaptureOutcome nextOutcome = await PerformanceCapture.CaptureJourneyAsync(nextOptions, "counter", window,
                _ => Task.FromResult(JsonSerializer.SerializeToElement(new { status = "complete" })),
                CancellationToken.None);
            Assert.That(nextOutcome.Complete, Is.True);
            using JsonDocument nextReport = JsonDocument.Parse(await File.ReadAllTextAsync(nextOutputPath));
            Assert.That(nextReport.RootElement.GetProperty("Journey").TryGetProperty("WorkloadFacts", out _), Is.False);
        }
        finally
        {
            File.Delete(cancelledOutputPath);
            File.Delete(nextOutputPath);
        }
    }
}
