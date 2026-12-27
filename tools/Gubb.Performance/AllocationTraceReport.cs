using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

internal static class AllocationTraceReport
{
    internal static AllocationReport Read(string inputPath)
    {
        string etlxPath = Path.Combine(Path.GetTempPath(), $"gubb-performance-{Guid.NewGuid():N}.etlx");
        try
        {
            string convertedPath = TraceLog.CreateFromEventPipeDataFile(inputPath, etlxPath, default);
            using var log = new TraceLog(convertedPath);
            var samples = new List<AllocationSample>();
            foreach (TraceEvent item in log.Events)
            {
                if (item is not GCAllocationTickTraceData tick)
                    continue;
                long weightBytes = tick.AllocationAmount64;
                if (weightBytes <= 0)
                    continue;
                string[] frames = ReadFrames(tick.CallStack());
                samples.Add(new AllocationSample(tick.TimeStampRelativeMSec / 1000.0,
                    tick.TypeName ?? "<missing>",
                    tick.ObjectSize, weightBytes, frames));
            }
            return Summarise(Path.GetFileName(inputPath), log.EventsLost, samples);
        }
        finally
        {
            if (File.Exists(etlxPath)) File.Delete(etlxPath);
        }
    }

    internal static AllocationReport Summarise(string fileName, int lostEvents, IReadOnlyList<AllocationSample> samples)
    {
        double? firstSecond = samples.Count == 0 ? null : samples.Min(sample => sample.TimeSeconds);
        double? lastSecond = samples.Count == 0 ? null : samples.Max(sample => sample.TimeSeconds);
        long weightedBytes = samples.Sum(sample => sample.WeightBytes);
        return new AllocationReport(fileName,
            samples.Count == 0 ? "No allocation samples were found." : "GC allocation tick samples; weighted bytes are sampled estimates, not an exact allocation log.",
            lostEvents, samples.Count, weightedBytes,
            samples.Count(sample => sample.Frames.Length == 0), firstSecond, lastSecond,
            samples.GroupBy(sample => sample.TypeName, StringComparer.Ordinal)
                .Select(group => new AllocationGroup(group.Key, group.Count(), group.Sum(sample => sample.WeightBytes)))
                .OrderByDescending(group => group.WeightedBytes).ToArray(),
            samples.Where(sample => sample.Frames.Length > 0)
                .GroupBy(sample => string.Join(" <- ", sample.Frames.Take(6)), StringComparer.Ordinal)
                .Select(group => new AllocationGroup(group.Key, group.Count(), group.Sum(sample => sample.WeightBytes)))
                .OrderByDescending(group => group.WeightedBytes).ToArray(),
            samples.GroupBy(sample => Math.Floor(sample.TimeSeconds))
                .OrderBy(group => group.Key)
                .Select(group => new AllocationGroup(group.Key.ToString("0", CultureInfo.InvariantCulture), group.Count(), group.Sum(sample => sample.WeightBytes)))
                .ToArray(), samples.ToArray());
    }

    private static string[] ReadFrames(TraceCallStack? stack)
    {
        var frames = new List<string>();
        for (TraceCallStack? frame = stack; frame is not null; frame = frame.Caller)
            if (!string.IsNullOrWhiteSpace(frame.CodeAddress.FullMethodName))
                frames.Add(frame.CodeAddress.FullMethodName);
        return frames.ToArray();
    }

    internal sealed record AllocationReport(string FileName, string SamplingNote, int LostEvents, int SampleCount,
        long WeightedBytes, int SamplesWithoutStack, double? FirstSecond, double? LastSecond,
        AllocationGroup[] Types, AllocationGroup[] AllocatingPaths, AllocationGroup[] TimeBuckets, AllocationSample[] Samples);
    internal sealed record AllocationGroup(string Name, int Count, long WeightedBytes);
    internal sealed record AllocationSample(double TimeSeconds, string TypeName,
        long? ObjectSizeBytes, long WeightBytes, string[] Frames);
}
