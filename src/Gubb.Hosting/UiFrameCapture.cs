using System.Diagnostics;

namespace Gubb.Hosting;

/// <summary>One timing statistic collected by a frame capture.</summary>
/// <param name="RecordedSamples">Number of samples included in the statistic.</param>
/// <param name="OmittedSamples">Number of samples not retained in the bounded capture.</param>
/// <param name="P95Milliseconds">The 95th-percentile duration in milliseconds, or null when no samples were recorded.</param>
/// <param name="MaximumMilliseconds">The maximum duration in milliseconds, or null when no samples were recorded.</param>
public readonly record struct UiFrameCaptureStatistic(int RecordedSamples, int OmittedSamples, double? P95Milliseconds, double? MaximumMilliseconds);

/// <summary>Immutable scalar results from one window frame capture.</summary>
/// <param name="Elapsed">Time from capture start to stop.</param>
/// <param name="SuccessfulHostDraws">Host draw calls that completed with a submitted frame.</param>
/// <param name="HostDrawRetries">Host draw calls that returned a retry result.</param>
/// <param name="ThrownDraws">Host draw calls that threw while drawing.</param>
/// <param name="StoppedInFlightDraws">Draw calls still in flight when capture stopped.</param>
/// <param name="PaintToDrawStart">Paint-request to renderer-start durations, in milliseconds.</param>
/// <param name="DrawDuration">Renderer draw-call durations, in milliseconds.</param>
/// <param name="SuccessfulDrawGap">Gaps between consecutive successful draws, in milliseconds.</param>
/// <param name="RendererMetricsAvailable">Whether renderer timing metrics were available from this window's renderer.</param>
/// <param name="RendererMetricsDraws">Draws that supplied accepted renderer metrics.</param>
/// <param name="RendererMetricsOmitted">Renderer metric records omitted because their values were invalid or outside accepted bounds.</param>
/// <param name="RendererRecordingTimeTotal">Total renderer command-recording time when metrics are available and at least one draw supplied them; otherwise null.</param>
/// <param name="DrawCommandsTotal">Total renderer commands in accepted metrics, or zero when metrics are unavailable.</param>
/// <param name="PreparedGlyphQuadsTotal">Total prepared glyph quads in accepted metrics, or zero when metrics are unavailable.</param>
/// <param name="RendererRecordingTime">Per-draw renderer command-recording durations, in milliseconds.</param>
public sealed record UiFrameCaptureSummary(
    TimeSpan Elapsed,
    int SuccessfulHostDraws,
    int HostDrawRetries,
    int ThrownDraws,
    int StoppedInFlightDraws,
    UiFrameCaptureStatistic PaintToDrawStart,
    UiFrameCaptureStatistic DrawDuration,
    UiFrameCaptureStatistic SuccessfulDrawGap,
    bool RendererMetricsAvailable,
    int RendererMetricsDraws,
    int RendererMetricsOmitted,
    TimeSpan? RendererRecordingTimeTotal,
    long DrawCommandsTotal,
    long PreparedGlyphQuadsTotal,
    UiFrameCaptureStatistic RendererRecordingTime);

/// <summary>Stops and reads a bounded capture of calls to a window's renderer.</summary>
public sealed class UiFrameCapture : IDisposable
{
    private readonly int _ownerThread;
    private Action<UiFrameCapture>? _onStopped;
    private readonly UiFrameCaptureAccumulator _accumulator;
    private readonly long _startedAt;
    private readonly long? _processAllocatedBytesAtStart;
    private UiFrameCaptureSummary? _summary;
    internal long? ProcessAllocatedBytes { get; private set; }
    internal bool InterruptedByApplication { get; private set; }

    internal UiFrameCapture(int ownerThread, Action<UiFrameCapture> onStopped, bool collectProcessAllocations)
    {
        _ownerThread = ownerThread;
        _onStopped = onStopped;
        _accumulator = new UiFrameCaptureAccumulator();
        _startedAt = Stopwatch.GetTimestamp();
        if (collectProcessAllocations)
            _processAllocatedBytesAtStart = GC.GetTotalAllocatedBytes(precise: false);
    }

    /// <summary>Gets the final summary, stopping the capture on first access.</summary>
    public UiFrameCaptureSummary Summary => Stop();

    /// <summary>Stops collection and returns the same immutable summary on every call.</summary>
    public UiFrameCaptureSummary Stop()
    {
        VerifyOwner();
        if (_summary is not null)
            return _summary;

        long stoppedAt = Stopwatch.GetTimestamp();
        if (_processAllocatedBytesAtStart is long allocatedBytesAtStart)
        {
            long allocatedBytesAtStop = GC.GetTotalAllocatedBytes(precise: false);
            long allocatedBytes = allocatedBytesAtStop - allocatedBytesAtStart;
            if (allocatedBytes >= 0)
                ProcessAllocatedBytes = allocatedBytes;
        }

        _summary = _accumulator.Freeze(_startedAt, stoppedAt);
        Action<UiFrameCapture>? onStopped = _onStopped;
        _onStopped = null;
        onStopped?.Invoke(this);
        return _summary;
    }

    internal void StopForApplicationTakeover()
    {
        InterruptedByApplication = true;
        Stop();
    }

    /// <summary>Stops the capture and keeps its immutable summary available.</summary>
    public void Dispose() => Stop();

    internal bool IsStopped => _summary is not null;
    internal void BeginDraw() => _accumulator.BeginDraw();
    internal void CompleteDraw(long paintStart, long drawStart, long drawEnd, bool result, UiRendererFrameMetrics? metrics)
    {
        if (_summary is null) _accumulator.CompleteDraw(paintStart, drawStart, drawEnd, result, metrics);
    }
    internal void ThrowDraw()
    {
        if (_summary is null) _accumulator.ThrowDraw();
    }
    internal void MarkRendererMetricsUnavailable()
    {
        if (_summary is null) _accumulator.MarkRendererMetricsUnavailable();
    }

    private void VerifyOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Frame captures must be stopped and read on their window's owner thread.");
    }
}

internal sealed class UiFrameCaptureAccumulator
{
    private const int Capacity = 8_192;
    private const long MaxCounterValue = 10_000_000;
    private readonly long[] _paintToDraw = new long[Capacity];
    private readonly long[] _drawDuration = new long[Capacity];
    private readonly long[] _successfulGap = new long[Capacity];
    private readonly long[] _recordingTime = new long[Capacity];
    private int _paintSamples, _drawSamples, _gapSamples, _recordingSamples;
    private int _paintOmitted, _drawOmitted, _gapOmitted, _recordingOmitted;
    private int _successful, _retries, _thrown, _stoppedInFlight, _inFlight;
    private long _paintMaximum, _drawMaximum, _gapMaximum, _recordingMaximum;
    private long _previousSuccessfulAt;
    private bool _rendererMetricsAvailable = true;
    private int _rendererMetricsDraws, _rendererMetricsOmitted;
    private long _recordingTotalTicks;
    private long _drawCommandsTotal, _glyphQuadsTotal;
    private bool _frozen;

    internal void BeginDraw() => _inFlight++;

    internal void MarkRendererMetricsUnavailable()
    {
        if (!_frozen) _rendererMetricsAvailable = false;
    }

    internal void ThrowDraw()
    {
        if (_frozen) return;
        if (_inFlight > 0) _inFlight--;
        _thrown++;
    }

    internal void CompleteDraw(long paintStart, long drawStart, long drawEnd, bool result, UiRendererFrameMetrics? metrics)
    {
        if (_frozen) return;
        if (_inFlight > 0) _inFlight--;
        AddSample(_paintToDraw, ref _paintSamples, ref _paintOmitted, ref _paintMaximum, drawStart - paintStart);
        AddSample(_drawDuration, ref _drawSamples, ref _drawOmitted, ref _drawMaximum, drawEnd - drawStart);
        if (!result) { _retries++; return; }
        _successful++;
        if (_previousSuccessfulAt != 0)
            AddSample(_successfulGap, ref _gapSamples, ref _gapOmitted, ref _gapMaximum, drawEnd - _previousSuccessfulAt);
        _previousSuccessfulAt = drawEnd;
        if (!metrics.HasValue) { _rendererMetricsAvailable = false; return; }
        UiRendererFrameMetrics value = metrics.Value;
        if (value.RecordingTime < TimeSpan.Zero || value.RecordingTime > TimeSpan.FromMinutes(1) ||
            value.DrawCommands < 0 || value.DrawCommands > MaxCounterValue ||
            value.PreparedGlyphQuads < 0 || value.PreparedGlyphQuads > MaxCounterValue)
        {
            _rendererMetricsOmitted++;
            return;
        }
        _rendererMetricsDraws++;
        _recordingTotalTicks = SaturatingAdd(_recordingTotalTicks, value.RecordingTime.Ticks);
        _drawCommandsTotal = SaturatingAdd(_drawCommandsTotal, value.DrawCommands);
        _glyphQuadsTotal = SaturatingAdd(_glyphQuadsTotal, value.PreparedGlyphQuads);
        long recordingStopwatchTicks = value.RecordingTime.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        AddSample(_recordingTime, ref _recordingSamples, ref _recordingOmitted, ref _recordingMaximum, recordingStopwatchTicks);
    }

    internal UiFrameCaptureSummary Freeze(long startedAt, long stoppedAt)
    {
        _frozen = true;
        if (_inFlight > 0) { _stoppedInFlight += _inFlight; _inFlight = 0; }
        return new UiFrameCaptureSummary(
            Stopwatch.GetElapsedTime(startedAt, stoppedAt), _successful, _retries, _thrown, _stoppedInFlight,
            CreateStatistic(_paintToDraw, _paintSamples, _paintOmitted, _paintMaximum),
            CreateStatistic(_drawDuration, _drawSamples, _drawOmitted, _drawMaximum),
            CreateStatistic(_successfulGap, _gapSamples, _gapOmitted, _gapMaximum),
            _rendererMetricsAvailable, _rendererMetricsDraws, _rendererMetricsOmitted,
            _rendererMetricsAvailable && _rendererMetricsDraws > 0 ? TimeSpan.FromTicks(_recordingTotalTicks) : null,
            _rendererMetricsAvailable ? _drawCommandsTotal : 0,
            _rendererMetricsAvailable ? _glyphQuadsTotal : 0,
            CreateStatistic(_recordingTime, _recordingSamples, _recordingOmitted, _recordingMaximum));
    }

    private static void AddSample(long[] samples, ref int count, ref int omitted, ref long maximum, long ticks)
    {
        if (ticks < 0) ticks = 0;
        if (ticks > maximum) maximum = ticks;
        if (count < samples.Length) samples[count++] = ticks;
        else omitted++;
    }

    private static UiFrameCaptureStatistic CreateStatistic(long[] samples, int count, int omitted, long maximum)
    {
        if (count == 0) return new(0, omitted, null, null);
        Array.Sort(samples, 0, count);
        int p95Index = Math.Clamp((int)Math.Ceiling(count * 0.95) - 1, 0, count - 1);
        return new(count, omitted, ToMilliseconds(samples[p95Index]), ToMilliseconds(maximum));
    }

    private static double ToMilliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;

    private static long SaturatingAdd(long left, long right) =>
        right > 0 && left > long.MaxValue - right ? long.MaxValue : left + right;
}

internal interface IUiFrameMetricsSource
{
    bool CollectFrameMetrics { get; set; }
    UiRendererFrameMetrics LastFrameMetrics { get; }
}

internal readonly record struct UiRendererFrameMetrics(TimeSpan RecordingTime, int DrawCommands, int PreparedGlyphQuads);
