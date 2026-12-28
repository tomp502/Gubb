using System.Diagnostics;
using NUnit.Framework;

namespace Gubb.Performance.Tests;

[TestFixture]
public sealed class CaptureMetricsTests
{
    [Test]
    public void MissingCountersAndGubbEventsStayUnavailableInsteadOfZero()
    {
        var metrics = new CaptureMetrics();

        MetricReport[] counters = metrics.Snapshot();
        GubbWorkReport work = metrics.SnapshotGubb();

        Assert.That(counters, Is.Not.Empty);
        Assert.That(counters.All(item => item.Status == "unavailable" && item.Value is null), Is.True);
        Assert.That(work.Status, Is.EqualTo("unavailable"));
        Assert.That(work.PhaseEvents, Is.Zero);
        Assert.That(work.StylePassEvents, Is.Zero);
        Assert.That(work.Style.Count, Is.Zero);
    }

    [Test]
    public void Gubb_phase_and_style_events_are_aggregated_into_the_work_report()
    {
        var metrics = new CaptureMetrics();
        Func<object?[], int, object?> readPayload = static (payload, index) => payload[index];
        long ticksPerSecond = Stopwatch.Frequency;
        // Neither maximum is the last reading, and they come from different events.
        object?[] firstPhase = [42, "layout", ticksPerSecond * 20, ticksPerSecond * 4, 3];
        object?[] secondPhase = [42, "layout", ticksPerSecond * 30, ticksPerSecond * 2, 7];
        object?[] lastPhase = [42, "layout", ticksPerSecond * 40, ticksPerSecond, 2];
        object?[] stylePayload = [42, ticksPerSecond * 50, ticksPerSecond * 11, ticksPerSecond, ticksPerSecond * 2,
            ticksPerSecond * 3, ticksPerSecond * 4, 1, 5];

        metrics.AcceptGubbPayload(1, firstPhase.Length, firstPhase, readPayload);
        metrics.AcceptGubbPayload(1, secondPhase.Length, secondPhase, readPayload);
        metrics.AcceptGubbPayload(1, lastPhase.Length, lastPhase, readPayload);
        metrics.AcceptGubbPayload(2, stylePayload.Length, stylePayload, readPayload);

        GubbWorkReport work = metrics.SnapshotGubb();
        GubbPhaseReport phase = work.Phases.Single(item => item.Phase == "layout");
        GubbStyleReport style = work.Style;

        Assert.That(work.Status, Is.EqualTo("available"));
        Assert.That(work.PhaseEvents, Is.EqualTo(3));
        Assert.That(work.StylePassEvents, Is.EqualTo(1));
        Assert.That(work.Phases, Has.Length.EqualTo(1));
        Assert.That(phase.Count, Is.EqualTo(3));
        Assert.That(phase.TotalSeconds, Is.EqualTo(7));
        Assert.That(phase.MaximumSeconds, Is.EqualTo(4));
        Assert.That(phase.MaximumDepth, Is.EqualTo(7));
        Assert.That(phase.NestedTotalsAreAdditive, Is.False);
        Assert.That(style.Count, Is.EqualTo(1));
        Assert.That(style.TotalSeconds, Is.EqualTo(11));
        Assert.That(style.DiscoverySeconds, Is.EqualTo(1));
        Assert.That(style.MatchingSeconds, Is.EqualTo(2));
        Assert.That(style.ResolvePublishSeconds, Is.EqualTo(3));
        Assert.That(style.SnapshotProofSeconds, Is.EqualTo(4));
    }

    [Test]
    public void NestedEventCounterPayloadKeepsGaugeLatestValueAndSumsIncrements()
    {
        var metrics = new CaptureMetrics();
        metrics.AcceptCounterPayload(CounterEvent("gc-heap-size", "Mean", "MB", "Mean", 12.5));
        metrics.AcceptCounterPayload(CounterEvent("gc-heap-size", "Mean", "MB", "Mean", 13.5));
        metrics.AcceptCounterPayload(CounterEvent("cpu-usage", "Mean", "%", "Mean", 10));
        metrics.AcceptCounterPayload(CounterEvent("cpu-usage", "Mean", "%", "Mean", 30));
        metrics.AcceptCounterPayload(CounterEvent("working-set", "Mean", "MB", "Mean", 20));
        metrics.AcceptCounterPayload(CounterEvent("working-set", "Mean", "MB", "Mean", 24));
        metrics.AcceptCounterPayload(CounterEvent("gen-0-gc-count", "Sum", "count", "Increment", 2.0, 1.25));
        metrics.AcceptCounterPayload(CounterEvent("gen-0-gc-count", "Sum", "count", "Increment", 3.0, 0.75));
        metrics.AcceptCounterPayload(CounterEvent("gen-1-gc-count", "Sum", "count", "Increment", 1.0, 2.0));
        metrics.AcceptCounterPayload(CounterEvent("gen-2-gc-count", "Sum", "count", "Increment", 4.0, 2.0));
        metrics.AcceptCounterPayload(CounterEvent("alloc-rate", "Sum", "B", "Increment", 20.0, 1.5));
        metrics.AcceptCounterPayload(CounterEvent("alloc-rate", "Sum", "B", "Increment", 30.0, 2.25));

        MetricReport[] counters = metrics.Snapshot();
        MetricReport heap = counters.Single(item => item.Name == "gc-heap-size");
        MetricReport heapAverage = counters.Single(item => item.Name == "gc-heap-size-average");
        MetricReport heapPeak = counters.Single(item => item.Name == "gc-heap-size-peak");
        MetricReport cpuAverage = counters.Single(item => item.Name == "cpu-usage-average");
        MetricReport cpuPeak = counters.Single(item => item.Name == "cpu-usage-peak");
        MetricReport workingSetAverage = counters.Single(item => item.Name == "working-set-average");
        MetricReport workingSetPeak = counters.Single(item => item.Name == "working-set-peak");
        MetricReport gen0 = counters.Single(item => item.Name == "gen-0-gc-count");
        MetricReport gen1 = counters.Single(item => item.Name == "gen-1-gc-count");
        MetricReport gen2 = counters.Single(item => item.Name == "gen-2-gc-count");
        MetricReport allocationRate = counters.Single(item => item.Name == "alloc-rate");

        Assert.That(heap.Value, Is.EqualTo(13.5));
        Assert.That(heap.Unit, Is.EqualTo("MB"));
        Assert.That(heap.Samples, Is.EqualTo(2));
        Assert.That(heap.Aggregation, Is.EqualTo("latest sample"));
        Assert.That(heapAverage.Value, Is.EqualTo(13));
        Assert.That(heapAverage.Samples, Is.EqualTo(2));
        Assert.That(heapAverage.Aggregation, Is.EqualTo("arithmetic sample average"));
        Assert.That(heapPeak.Value, Is.EqualTo(13.5));
        Assert.That(heapPeak.Samples, Is.EqualTo(2));
        Assert.That(heapPeak.Aggregation, Is.EqualTo("sampled peak"));
        Assert.That(cpuAverage.Value, Is.EqualTo(20));
        Assert.That(cpuPeak.Value, Is.EqualTo(30));
        Assert.That(workingSetAverage.Value, Is.EqualTo(22));
        Assert.That(workingSetPeak.Value, Is.EqualTo(24));
        Assert.That(gen0.Value, Is.EqualTo(5));
        Assert.That(gen0.Unit, Is.EqualTo("count"));
        Assert.That(gen0.Samples, Is.EqualTo(2));
        Assert.That(gen0.Aggregation, Is.EqualTo("sum of EventCounter increments"));
        Assert.That(gen0.ObservedSeconds, Is.EqualTo(2));
        Assert.That(gen1.ObservedSeconds, Is.EqualTo(2));
        Assert.That(gen2.ObservedSeconds, Is.EqualTo(2));
        Assert.That(allocationRate.Value, Is.EqualTo(50));
        Assert.That(allocationRate.Unit, Is.EqualTo("B"));
        Assert.That(allocationRate.Aggregation, Is.EqualTo("sum of EventCounter increments"));
        Assert.That(allocationRate.ObservedSeconds, Is.EqualTo(3.75));
    }

    [Test]
    public void Sum_counter_without_increment_does_not_add_mean_or_count()
    {
        var metrics = new CaptureMetrics();
        metrics.AcceptCounterPayload(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Name"] = "gen-1-gc-count",
            ["CounterType"] = "Sum",
            ["Mean"] = 999d,
            ["Count"] = 999d,
            ["IntervalSec"] = 1d
        });

        MetricReport counter = metrics.Snapshot().Single(item => item.Name == "gen-1-gc-count");

        Assert.That(counter.Status, Is.EqualTo("unavailable"));
        Assert.That(counter.Value, Is.Null);
        Assert.That(counter.ObservedSeconds, Is.Null);
    }

    [TestCase(null)]
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void InvalidAllocationIntervalMakesCoverageUnknownForTheWholeCapture(double? intervalSeconds)
    {
        var metrics = new CaptureMetrics();
        metrics.AcceptCounterPayload(CounterEvent("alloc-rate", "Sum", "B", "Increment", 20, intervalSeconds));
        metrics.AcceptCounterPayload(CounterEvent("alloc-rate", "Sum", "B", "Increment", 30, 1));

        MetricReport allocationRate = metrics.Snapshot().Single(item => item.Name == "alloc-rate");

        Assert.That(allocationRate.Value, Is.EqualTo(50));
        Assert.That(allocationRate.ObservedSeconds, Is.Null);
    }

    [Test]
    public void AllocationCoverageUsesTheAcceptedIncrementInterval()
    {
        var metrics = new CaptureMetrics();
        metrics.AcceptCounterPayload(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Name"] = "alloc-rate",
            ["CounterType"] = "Sum",
            ["Increment"] = 25d,
            ["Mean"] = 900d,
            ["IntervalSec"] = 1.25d
        });

        MetricReport allocationRate = metrics.Snapshot().Single(item => item.Name == "alloc-rate");

        Assert.That(allocationRate.Value, Is.EqualTo(25));
        Assert.That(allocationRate.ObservedSeconds, Is.EqualTo(1.25));
    }

    [Test]
    public async Task ExistingOutputIsNotOverwritten()
    {
        string outputPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-{Guid.NewGuid():N}.json");
        const string original = "existing evidence";
        await File.WriteAllTextAsync(outputPath, original);

        try
        {
            var options = new CaptureOptions(Environment.ProcessId, TimeSpan.FromSeconds(1), outputPath,
                Detailed: false);

            await Assert.ThrowsAsync<IOException>(async () =>
                await PerformanceCapture.CaptureAsync(options, CancellationToken.None));
            Assert.That(await File.ReadAllTextAsync(outputPath), Is.EqualTo(original));
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    private static Dictionary<string, object> CounterEvent(string name, string counterType, string units,
        string valueName, double value, double? intervalSeconds = null)
    {
        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Name"] = name,
            ["CounterType"] = counterType,
            ["DisplayUnits"] = units,
            [valueName] = value
        };

        if (intervalSeconds is not null)
            payload["IntervalSec"] = intervalSeconds.Value;

        return new Dictionary<string, object>(StringComparer.Ordinal) { ["Payload"] = payload };
    }
}
