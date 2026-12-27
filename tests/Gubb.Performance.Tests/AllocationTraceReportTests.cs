using NUnit.Framework;

namespace Gubb.Performance.Tests;

[TestFixture]
public sealed class AllocationTraceReportTests
{
    [Test]
    public void Summary_keeps_unstacked_samples_and_groups_weights_by_type_path_and_second()
    {
        AllocationTraceReport.AllocationSample[] samples =
        [
            new(1.1, "App.Widget", 32, 1024, ["Demo.View.Build", "Demo.App.Run"]),
            new(1.8, "App.Widget", null, 512, []),
            new(2.1, "Other", 8, 64, ["Demo.Other.Make"])
        ];

        AllocationTraceReport.AllocationReport report = AllocationTraceReport.Summarise("sample.nettrace", 3, samples);

        Assert.That(report.SampleCount, Is.EqualTo(3));
        Assert.That(report.WeightedBytes, Is.EqualTo(1600));
        Assert.That(report.SamplesWithoutStack, Is.EqualTo(1));
        Assert.That(report.Types.Single(group => group.Name == "App.Widget").Count, Is.EqualTo(2));
        Assert.That(report.AllocatingPaths.Any(group => group.Name == "Demo.View.Build <- Demo.App.Run"), Is.True);
        Assert.That(report.TimeBuckets.Single(group => group.Name == "1").WeightedBytes, Is.EqualTo(1536));
        Assert.That(report.Samples.Length, Is.EqualTo(3));
    }
}
