using System.Diagnostics;

namespace Gubb.Hosting;

/// <summary>A point-in-time copy of the timing observations published by a window.</summary>
/// <param name="PublishedAtTimestamp">Stopwatch ticks at the observation that caused publication, for monotonic age calculation.</param>
/// <param name="LastSuccessfulDrawTimestamp">Stopwatch ticks at the last successful host draw, or null when no draw has succeeded.</param>
/// <param name="LastSampledPostTimestamp">Stopwatch ticks when the last sampled callback began, or null before one was observed.</param>
/// <param name="SuccessfulHostDrawsPerSecond">Successful host draws per second over the current sample window, when available.</param>
/// <param name="DrawRateIsLowerBound">Whether omitted samples mean the reported draw rate is a lower bound.</param>
/// <param name="LastSuccessfulDrawGap">Elapsed time between the two most recent successful host draws, when both exist.</param>
/// <param name="PaintPreparation">Elapsed time from paint request to renderer draw start for the latest sample.</param>
/// <param name="DrawDuration">Elapsed time spent in the latest renderer draw call.</param>
/// <param name="SampledPostWait">Elapsed time spent waiting for the latest sampled posted callback.</param>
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
    private const int DrawCapacity = 512;
    private static readonly long PublishInterval = Stopwatch.Frequency / 4;
    private readonly long[] _draws = new long[DrawCapacity];
    private UiTimingSnapshot? _latest;
    private int _drawCount, _drawNext;
    private long _startedAt, _previousDraw, _lastGap, _lastPrep, _lastDraw;
    private bool _hasPrepDraw;
    private long _lastPostWait, _lastPostAt, _lastPublish, _lastFormat;
    private string? _diagnosticsText;

    internal UiTimingReadHandle(long startedAt) => _startedAt = startedAt;

    /// <summary>Returns the latest published snapshot, or null before the first publication.</summary>
    public UiTimingSnapshot? ReadLatest() => Volatile.Read(ref _latest);

    internal string? DiagnosticsText => _diagnosticsText;

    internal void RecordDraw(long paintStartedAt, long drawStartedAt, long drawFinishedAt, bool succeeded)
    {
        _lastPrep = Math.Max(0, drawStartedAt - paintStartedAt);
        _lastDraw = Math.Max(0, drawFinishedAt - drawStartedAt);
        _hasPrepDraw = true;
        if (succeeded)
        {
            if (_previousDraw != 0) _lastGap = drawFinishedAt - _previousDraw;
            _previousDraw = drawFinishedAt;
            _draws[_drawNext] = drawFinishedAt;
            _drawNext = (_drawNext + 1) % _draws.Length;
            if (_drawCount < _draws.Length) _drawCount++;
        }
        Publish(drawFinishedAt);
    }

    internal void RecordPostWait(long wait, long observedAt)
    {
        _lastPostWait = wait;
        _lastPostAt = observedAt;
        Publish(observedAt);
    }

    internal void RefreshDiagnostics(long now)
    {
        if (now - _lastFormat < PublishInterval) return;
        _lastFormat = now;
        long window = Stopwatch.Frequency * 2;
        (double? drawRate, bool capped) = GetDrawRate(now);
        string rate = drawRate is null ? "warm-up" : $"{(capped ? ">=" : "")}{drawRate.Value:0.0}/s";
        string gap = _drawCount < 2 ? "unavailable" : FormatTiming(_lastGap);
        string prep = !_hasPrepDraw ? "unavailable" : FormatTiming(_lastPrep);
        string draw = !_hasPrepDraw ? "unavailable" : FormatTiming(_lastDraw);
        string post = _lastPostAt == 0 ? "unavailable" : now - _lastPostAt > window ? "stale" : FormatTiming(_lastPostWait);
        _diagnosticsText = $"Host draws {rate} · gap {gap} · prep {prep} · draw {draw} · post wait {post} · as of {DateTimeOffset.Now:HH:mm:ss}";
    }

    private void Publish(long observedAt)
    {
        if (observedAt - _lastPublish < PublishInterval) return;
        _lastPublish = observedAt;
        (double? rate, bool lowerBound) = GetDrawRate(observedAt);
        Interlocked.Exchange(ref _latest, new UiTimingSnapshot(
            observedAt,
            _previousDraw == 0 ? null : _previousDraw,
            _lastPostAt == 0 ? null : _lastPostAt,
            rate,
            lowerBound,
            _drawCount < 2 ? null : ToDuration(_lastGap),
            !_hasPrepDraw ? null : ToDuration(_lastPrep),
            !_hasPrepDraw ? null : ToDuration(_lastDraw),
            _lastPostAt == 0 ? null : ToDuration(_lastPostWait)));
    }

    private (double? Rate, bool IsLowerBound) GetDrawRate(long now)
    {
        long window = Stopwatch.Frequency * 2;
        int count = 0;
        for (int i = 0; i < _drawCount; i++)
        {
            long at = _draws[i];
            if (at != 0 && now - at <= window) count++;
        }
        bool capped = _drawCount == _draws.Length && now - _draws[_drawNext] <= window;
        double? rate = _startedAt == 0 || now - _startedAt < window ? null : count / 2d;
        return (rate, rate.HasValue && capped);
    }

    private static string FormatTiming(long ticks) => $"{ticks * 1000d / Stopwatch.Frequency:0.0} ms";

    internal static TimeSpan ToDuration(long stopwatchTicks) =>
        TimeSpan.FromSeconds((double)stopwatchTicks / Stopwatch.Frequency);
}
