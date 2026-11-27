using System.Diagnostics;

namespace Gubb.Hosting;

/// <summary>A point-in-time copy of the timing observations published by a window.</summary>
/// <param name="PublishedAtTimestamp">Stopwatch ticks at the observation that caused publication, for monotonic age calculation.</param>
/// <param name="LastSuccessfulDrawTimestamp">Stopwatch ticks at the last successful host draw, or null when no draw has succeeded.</param>
/// <param name="LastSampledPostTimestamp">Stopwatch ticks when the last sampled callback began, or null before one was observed.</param>
public sealed record UiTimingSnapshot(
    long PublishedAtTimestamp,
    long? LastSuccessfulDrawTimestamp,
    long? LastSampledPostTimestamp,
    double? SuccessfulHostDrawsPerSecond,
    bool DrawRateIsLowerBound,
    TimeSpan? LastSuccessfulDrawGap,
    TimeSpan? PaintPreparation,
    TimeSpan? DrawDuration,
    TimeSpan? SampledPostWait);

/// <summary>Reads the latest immutable timing snapshot without accessing its source window.</summary>
public sealed class UiTimingReadHandle
{
    private UiTimingSnapshot? _latest;

    internal UiTimingReadHandle() { }

    /// <summary>Returns the latest published snapshot, or null before the first publication.</summary>
    public UiTimingSnapshot? ReadLatest() => Volatile.Read(ref _latest);

    internal void Publish(UiTimingSnapshot snapshot) => Interlocked.Exchange(ref _latest, snapshot);

    internal static TimeSpan ToDuration(long stopwatchTicks) =>
        TimeSpan.FromSeconds((double)stopwatchTicks / Stopwatch.Frequency);
}
