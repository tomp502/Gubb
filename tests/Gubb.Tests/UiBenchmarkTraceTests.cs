using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using Gubb.Diagnostics;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
[NonParallelizable]
public sealed class UiBenchmarkTraceTests
{
    [Test]
    public void StylePassTotalsReportBoundedStagesAndRestoreNestedAmbientIdentity()
    {
        using var listener = new BenchmarkTraceListener();

        Assert.That(UiBenchmarkTrace.BeginStylePassTiming(), Is.Null,
            "Style timing must be absent without an enabled ambient window scope.");

        using (UiBenchmarkTrace.Begin(1101, "outer"))
        {
            using (UiBenchmarkTrace.StylePassTiming outer = UiBenchmarkTrace.BeginStylePassTiming()!)
            {
                outer.SetStage(UiBenchmarkTrace.StylePassStage.Matching);
                outer.SetStage(UiBenchmarkTrace.StylePassStage.ResolvePublish);
                outer.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
                outer.Complete();
            }

            using (UiBenchmarkTrace.Begin(2202, "inner"))
            using (UiBenchmarkTrace.StylePassTiming inner = UiBenchmarkTrace.BeginStylePassTiming()!)
            {
                inner.SetStage(UiBenchmarkTrace.StylePassStage.Matching);
                inner.SetStage(UiBenchmarkTrace.StylePassStage.ResolvePublish);
            }

            using (UiBenchmarkTrace.StylePassTiming restored = UiBenchmarkTrace.BeginStylePassTiming()!)
            {
                restored.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
                restored.Complete();
            }
        }

        BenchmarkStyleEvent[] styleEvents = listener.StyleEvents.ToArray();
        Assert.That(styleEvents, Has.Length.EqualTo(3));
        AssertStyleEvent(styleEvents[0], window: 1101, depth: 1, completed: 1);
        AssertStyleEvent(styleEvents[1], window: 2202, depth: 2, completed: 0);
        AssertStyleEvent(styleEvents[2], window: 1101, depth: 1, completed: 1);

        BenchmarkPhaseEvent[] phases = listener.PhaseEvents.ToArray();
        Assert.That(phases.Select(item => (item.Window, item.Phase, item.Depth)), Is.EqualTo(new[]
        {
            (2202, "inner", 2),
            (1101, "outer", 1)
        }));
    }

    private static void AssertStyleEvent(BenchmarkStyleEvent item, int window, int depth, int completed)
    {
        Assert.Multiple(() =>
        {
            Assert.That(item.Window, Is.EqualTo(window));
            Assert.That(item.Depth, Is.EqualTo(depth));
            Assert.That(item.Completed, Is.EqualTo(completed));
            Assert.That(item.TotalTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.DiscoveryTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.MatchingTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.ResolvePublishTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.SnapshotProofTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.DiscoveryTicks + item.MatchingTicks + item.ResolvePublishTicks + item.SnapshotProofTicks,
                Is.EqualTo(item.TotalTicks));
        });
    }

    private readonly record struct BenchmarkStyleEvent(int Window, long TotalTicks, long DiscoveryTicks,
        long MatchingTicks, long ResolvePublishTicks, long SnapshotProofTicks, int Completed, int Depth);

    private readonly record struct BenchmarkPhaseEvent(int Window, string Phase, int Depth);

    private sealed class BenchmarkTraceListener : EventListener
    {
        private const string TraceSourceName = "Gubb-BenchmarkWorkTrace";

        internal ConcurrentQueue<BenchmarkStyleEvent> StyleEvents { get; } = new();
        internal ConcurrentQueue<BenchmarkPhaseEvent> PhaseEvents { get; } = new();

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == TraceSourceName)
                EnableEvents(eventSource, EventLevel.Verbose, EventKeywords.All);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventSource.Name != TraceSourceName || eventData.Payload is not { } payload)
                return;

            if (eventData.EventId == 2)
            {
                StyleEvents.Enqueue(new BenchmarkStyleEvent(
                    Number(payload, 0), Number64(payload, 2), Number64(payload, 3), Number64(payload, 4),
                    Number64(payload, 5), Number64(payload, 6), Number(payload, 7), Number(payload, 8)));
            }
            else if (eventData.EventId == 1)
            {
                PhaseEvents.Enqueue(new BenchmarkPhaseEvent(Number(payload, 0),
                    Convert.ToString(payload[1], System.Globalization.CultureInfo.InvariantCulture)!, Number(payload, 4)));
            }
        }

        private static int Number(IReadOnlyList<object?> payload, int index) =>
            Convert.ToInt32(payload[index], System.Globalization.CultureInfo.InvariantCulture);

        private static long Number64(IReadOnlyList<object?> payload, int index) =>
            Convert.ToInt64(payload[index], System.Globalization.CultureInfo.InvariantCulture);
    }
}
