using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using Gubb.Hosting;

namespace Gubb.LiveDashboard;

internal sealed class BenchmarkWorkTrace
{
    private const string SourceName = "Gubb-BenchmarkWorkTrace";
    private const int RecentCapacity = 2_048;
    private const int PostCapCapacity = RecentCapacity - 1;
    private readonly object? _gate;
    private readonly TimelineRecord[]? _beforeCap;
    private readonly TimelineRecord[]? _afterCap;
    private readonly Dictionary<string, PhaseTotals>? _totals;
    private readonly TraceListener? _listener;
    private readonly int _windowIdentity;
    private readonly long _startedAt;
    private int _beforeStart, _beforeCount, _afterStart, _afterCount, _maxDepth;
    private long _totalRecords;
    private TimelineRecord? _capRecord;
    private string? _finalSummary;
    private readonly bool _enabled;

    internal BenchmarkWorkTrace(UiWindow mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        _windowIdentity = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(mainWindow);
        _startedAt = Stopwatch.GetTimestamp();
        _enabled = string.Equals(Environment.GetEnvironmentVariable("GUBB_BENCHMARK_TRACE"), "1", StringComparison.Ordinal);
        if (_enabled)
        {
            _gate = new object();
            _beforeCap = new TimelineRecord[RecentCapacity];
            _afterCap = new TimelineRecord[PostCapCapacity];
            _totals = new Dictionary<string, PhaseTotals>(StringComparer.Ordinal);
            _listener = new TraceListener(this);
            _listener.EnableExistingSources();
        }
    }

    internal void RecordCap(long stopwatchTimestamp, int logicalDepth, long oldestOutstandingStopwatchTimestamp)
    {
        if (!_enabled) return;
        lock (_gate!)
        {
            if (_finalSummary is not null || _capRecord is not null) return;
            _capRecord = new TimelineRecord(stopwatchTimestamp, 0, logicalDepth,
                oldestOutstandingStopwatchTimestamp, "CAP");
            _totalRecords++;
        }
    }

    internal string Stop()
    {
        if (!_enabled) return string.Empty;
        lock (_gate!)
        {
            if (_finalSummary is not null) return _finalSummary;
            long finishedAt = Stopwatch.GetTimestamp();
            AddRecordLocked(new TimelineRecord(finishedAt, 0, 0, 0, "FINISH"));
            _finalSummary = FormatLocked(finishedAt);
        }
        try { _listener?.Dispose(); } catch { }
        return _finalSummary!;
    }

    private void OnTraceEvent(EventWrittenEventArgs eventData)
    {
        try
        {
            if (!_enabled || eventData.EventId != 1 || eventData.Payload is not { Count: >= 5 } payload ||
                Convert.ToInt32(payload[0], CultureInfo.InvariantCulture) != _windowIdentity) return;
            string phase = Convert.ToString(payload[1], CultureInfo.InvariantCulture) ?? "phase";
            long timestamp = Convert.ToInt64(payload[2], CultureInfo.InvariantCulture);
            long duration = Convert.ToInt64(payload[3], CultureInfo.InvariantCulture);
            int depth = Convert.ToInt32(payload[4], CultureInfo.InvariantCulture);
            lock (_gate!)
            {
                if (_finalSummary is not null) return;
                AddRecordLocked(new TimelineRecord(timestamp, duration, depth, 0, phase));
                _maxDepth = Math.Max(_maxDepth, depth);
                _totals!.TryGetValue(phase, out PhaseTotals totals);
                _totals[phase] = new PhaseTotals(totals.Count + 1, totals.TotalTicks + duration, Math.Max(totals.MaxTicks, duration));
            }
        }
        catch { }
    }

    private void AddRecordLocked(TimelineRecord record)
    {
        _totalRecords++;
        TimelineRecord[] ring = _capRecord is null ? _beforeCap! : _afterCap!;
        ref int start = ref (_capRecord is null ? ref _beforeStart : ref _afterStart);
        ref int count = ref (_capRecord is null ? ref _beforeCount : ref _afterCount);
        if (count < ring.Length)
        {
            ring[(start + count) % ring.Length] = record;
            count++;
        }
        else
        {
            ring[start] = record;
            start = (start + 1) % ring.Length;
        }
    }

    private string FormatLocked(long now)
    {
        int retained = _beforeCount + (_capRecord.HasValue ? 1 : 0) + _afterCount;
        long omitted = _totalRecords - retained;
        var lines = new List<string>(retained + _totals!.Count + 4)
        {
            string.Create(CultureInfo.InvariantCulture,
                $"Work trace: elapsed={Seconds(now - _startedAt)}s; records={retained} kept/{omitted} omitted; max nesting={_maxDepth}")
        };
        if (_capRecord is { } cap)
        {
            string oldest = cap.OldestTimestamp > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{Seconds(cap.Timestamp - cap.OldestTimestamp)}s")
                : "unavailable";
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"Cap: t={Seconds(cap.Timestamp - _startedAt)}s queue depth={cap.Depth}; oldest outstanding={oldest}"));
        }
        else lines.Add("Cap: not recorded");
        lines.Add("Phases (count, total, max):");
        foreach ((string phase, PhaseTotals totals) in _totals!.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"  {phase}: {totals.Count}, {Seconds(totals.TotalTicks)}s, {Seconds(totals.MaxTicks)}s"));
        lines.Add("Timeline (t, duration, depth, phase):");
        AppendRing(lines, _beforeCap!, _beforeStart, _beforeCount);
        if (_capRecord is { } capLine) AppendRecord(lines, capLine);
        AppendRing(lines, _afterCap!, _afterStart, _afterCount);
        return string.Join(Environment.NewLine, lines);
    }

    private void AppendRing(List<string> lines, TimelineRecord[] ring, int start, int count)
    {
        for (int index = 0; index < count; index++)
            AppendRecord(lines, ring[(start + index) % ring.Length]);
    }

    private void AppendRecord(List<string> lines, TimelineRecord record)
    {
        string depthLabel = record.Phase == "CAP" ? $"queue-depth={record.Depth}" : $"depth={record.Depth}";
        lines.Add(string.Create(CultureInfo.InvariantCulture,
            $"  {Seconds(record.Timestamp - _startedAt)}s, {Seconds(record.DurationTicks)}s, {depthLabel}, {record.Phase}"));
    }

    private static string Seconds(long stopwatchTicks) => (stopwatchTicks / (double)Stopwatch.Frequency).ToString("F6", CultureInfo.InvariantCulture);

    private sealed class TraceListener(BenchmarkWorkTrace owner) : EventListener
    {
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            base.OnEventSourceCreated(eventSource);
            if (eventSource.Name == SourceName) EnableEvents(eventSource, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData) => owner.OnTraceEvent(eventData);

        internal void EnableExistingSources()
        {
            foreach (EventSource source in EventSource.GetSources())
                if (source.Name == SourceName) EnableEvents(source, EventLevel.Verbose);
        }
    }

    private readonly record struct TimelineRecord(long Timestamp, long DurationTicks, int Depth,
        long OldestTimestamp, string Phase);
    private readonly record struct PhaseTotals(long Count, long TotalTicks, long MaxTicks);
}
