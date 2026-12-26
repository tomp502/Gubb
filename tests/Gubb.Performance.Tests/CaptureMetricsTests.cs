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
    public void NestedEventCounterPayloadKeepsGaugeLatestValueAndSumsIncrements()
    {
        var metrics = new CaptureMetrics();
        metrics.AcceptCounterPayload(CounterEvent("gc-heap-size", "Mean", "MB", "Mean", 12.5));
        metrics.AcceptCounterPayload(CounterEvent("gc-heap-size", "Mean", "MB", "Mean", 13.5));
        metrics.AcceptCounterPayload(CounterEvent("cpu-usage", "Mean", "%", "Mean", 10));
        metrics.AcceptCounterPayload(CounterEvent("cpu-usage", "Mean", "%", "Mean", 30));
        metrics.AcceptCounterPayload(CounterEvent("working-set", "Mean", "MB", "Mean", 20));
        metrics.AcceptCounterPayload(CounterEvent("working-set", "Mean", "MB", "Mean", 24));
        metrics.AcceptCounterPayload(CounterEvent("gen-0-gc-count", "Sum", "count", "Increment", 2.0));
        metrics.AcceptCounterPayload(CounterEvent("gen-0-gc-count", "Sum", "count", "Increment", 3.0));
        metrics.AcceptCounterPayload(CounterEvent("alloc-rate", "Sum", "B", "Increment", 20.0));
        metrics.AcceptCounterPayload(CounterEvent("alloc-rate", "Sum", "B", "Increment", 30.0));

        MetricReport[] counters = metrics.Snapshot();
        MetricReport heap = counters.Single(item => item.Name == "gc-heap-size");
        MetricReport heapAverage = counters.Single(item => item.Name == "gc-heap-size-average");
        MetricReport heapPeak = counters.Single(item => item.Name == "gc-heap-size-peak");
        MetricReport cpuAverage = counters.Single(item => item.Name == "cpu-usage-average");
        MetricReport cpuPeak = counters.Single(item => item.Name == "cpu-usage-peak");
        MetricReport workingSetAverage = counters.Single(item => item.Name == "working-set-average");
        MetricReport workingSetPeak = counters.Single(item => item.Name == "working-set-peak");
        MetricReport gen0 = counters.Single(item => item.Name == "gen-0-gc-count");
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
        Assert.That(allocationRate.Value, Is.EqualTo(50));
        Assert.That(allocationRate.Unit, Is.EqualTo("B"));
        Assert.That(allocationRate.Aggregation, Is.EqualTo("sum of EventCounter increments"));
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
        string valueName, double value) => new(StringComparer.Ordinal)
        {
            ["Payload"] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["Name"] = name,
                ["CounterType"] = counterType,
                ["DisplayUnits"] = units,
                [valueName] = value
            }
        };
}
