using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text;
using System.Text.Json;
using Gubb.Diagnostics;
using Gubb.Hosting;

namespace Gubb.Designer;

internal sealed class DesignerResizeTrace : EventListener
{
    private const int Capacity = 32_768;
    private readonly object _gate = new();
    private readonly TraceEvent[] _events = new TraceEvent[Capacity];
    private readonly string _path;
    private readonly int _windowIdentity;
    private int _count;
    private int _omitted;
    private int _malformed;
    private long _sequence;
    private volatile bool _recording;
    private DateTimeOffset _startedUtc;
    private long _startedTimestamp;
    private int _startedThread;
    private UiFrameCapture? _frameCapture;

    internal DesignerResizeTrace(string path, UiWindow window)
    {
        _path = path;
        _windowIdentity = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(window);
    }

    internal int WindowIdentity => _windowIdentity;
    internal bool IsRecording { get { lock (_gate) return _recording; } }

    internal UiBenchmarkTrace.Scope Begin(string phase) =>
        _recording ? UiBenchmarkTrace.Begin(_windowIdentity, phase) : default;

    internal bool Start(UiWindow window)
    {
        lock (_gate)
        {
            if (_recording) return false;
            _count = 0;
            _omitted = 0;
            _malformed = 0;
            _startedUtc = DateTimeOffset.UtcNow;
            _startedTimestamp = Stopwatch.GetTimestamp();
            _startedThread = Environment.CurrentManagedThreadId;
            _recording = true;
        }

        try
        {
            EnableEvents(UiBenchmarkTraceSource.Log, EventLevel.Verbose);
            _frameCapture = window.BeginFrameCapture();
            return true;
        }
        catch
        {
            try { DisableEvents(UiBenchmarkTraceSource.Log); }
            finally { lock (_gate) _recording = false; }
            throw;
        }
    }

    internal string StopAndWrite()
    {
        DisableEvents(UiBenchmarkTraceSource.Log);
        lock (_gate) _recording = false;
        long stoppedTimestamp = Stopwatch.GetTimestamp();
        UiFrameCapture? capture = _frameCapture;
        _frameCapture = null;
        UiFrameCaptureSummary? summary = capture?.Stop();

        TraceEvent[] events;
        int count, omitted, malformed, startedThread;
        DateTimeOffset startedUtc;
        long startedTimestamp;
        long sequence;
        lock (_gate)
        {
            count = _count;
            events = new TraceEvent[count];
            Array.Copy(_events, events, count);
            omitted = _omitted;
            malformed = _malformed;
            startedThread = _startedThread;
            startedUtc = _startedUtc;
            startedTimestamp = _startedTimestamp;
            sequence = ++_sequence;
        }

        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        using var writer = new StreamWriter(_path, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        WriteJsonLine(writer, new
        {
            kind = "capture-start",
            sequence,
            startedUtc,
            stoppedUtc = DateTimeOffset.UtcNow,
            startedTimestamp,
            stoppedTimestamp,
            stopwatchFrequency = Stopwatch.Frequency,
            windowIdentity = _windowIdentity,
            startedThreadId = startedThread,
            sourceAssembly = typeof(Program).Assembly.GetName().Version?.ToString(),
            eventCount = count,
            omittedEvents = omitted,
            malformedEvents = malformed,
            capacity = Capacity
        });
        foreach (TraceEvent item in events)
        {
            if (item.StylePass is { } stylePass)
            {
                WriteJsonLine(writer, new
                {
                    kind = "style-breakdown",
                    item.WindowIdentity,
                    item.Timestamp,
                    totalTicks = stylePass.TotalTicks,
                    discoveryTicks = stylePass.DiscoveryTicks,
                    matchingTicks = stylePass.MatchingTicks,
                    resolvePublishTicks = stylePass.ResolvePublishTicks,
                    snapshotProofTicks = stylePass.SnapshotProofTicks,
                    completed = stylePass.Completed,
                    item.Depth,
                    item.ThreadId
                });
            }
            else
            {
                WriteJsonLine(writer, new
                {
                    kind = "phase",
                    item.WindowIdentity,
                    item.Phase,
                    item.Timestamp,
                    item.Duration,
                    item.Depth,
                    item.ThreadId
                });
            }
        }
        if (summary is not null) WriteJsonLine(writer, new { kind = "frame-summary", summary });
        writer.Flush();
        return _path;
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (!ReferenceEquals(eventData.EventSource, UiBenchmarkTraceSource.Log) || eventData.EventId is not (1 or 2))
            return;
        IList<object?>? payload = eventData.Payload;
        TraceEvent traceEvent;
        if (eventData.EventId == 1 && payload is { Count: 5 } && payload[0] is int phaseWindowIdentity &&
            payload[1] is string phase && payload[2] is long timestamp &&
            payload[3] is long duration && payload[4] is int phaseDepth)
        {
            if (phaseWindowIdentity != _windowIdentity) return;
            traceEvent = new TraceEvent(phaseWindowIdentity, phase, timestamp, duration, phaseDepth,
                Environment.CurrentManagedThreadId, null);
        }
        else if (eventData.EventId == 2 && payload is { Count: 9 } && payload[0] is int styleWindowIdentity &&
            payload[1] is long styleTimestamp && payload[2] is long totalTicks &&
            payload[3] is long discoveryTicks && payload[4] is long matchingTicks &&
            payload[5] is long resolvePublishTicks && payload[6] is long snapshotProofTicks &&
            payload[7] is int completed && payload[8] is int styleDepth &&
            totalTicks >= 0 && discoveryTicks >= 0 && matchingTicks >= 0 &&
            resolvePublishTicks >= 0 && snapshotProofTicks >= 0 && completed is 0 or 1 && styleDepth >= 1)
        {
            if (styleWindowIdentity != _windowIdentity) return;
            var stylePass = new StylePassBreakdown(totalTicks, discoveryTicks, matchingTicks,
                resolvePublishTicks, snapshotProofTicks, completed == 1);
            traceEvent = new TraceEvent(styleWindowIdentity, null, styleTimestamp, totalTicks, styleDepth,
                Environment.CurrentManagedThreadId, stylePass);
        }
        else
        {
            lock (_gate) if (_recording) _malformed++;
            return;
        }

        lock (_gate)
        {
            if (!_recording) return;
            if (_count == _events.Length) { _omitted++; return; }
            _events[_count++] = traceEvent;
        }
    }

    public override void Dispose()
    {
        try
        {
            if (IsRecording)
            {
                string path = StopAndWrite();
                Console.WriteLine($"Designer resize timing written on shutdown: {path}");
            }
        }
        finally { base.Dispose(); }
    }

    private static void WriteJsonLine(TextWriter writer, object value) =>
        writer.WriteLine(JsonSerializer.Serialize(value));

    private sealed record StylePassBreakdown(long TotalTicks, long DiscoveryTicks, long MatchingTicks,
        long ResolvePublishTicks, long SnapshotProofTicks, bool Completed);

    private readonly record struct TraceEvent(int WindowIdentity, string? Phase, long Timestamp,
        long Duration, int Depth, int ThreadId, StylePassBreakdown? StylePass);
}
