using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;

namespace Gubb.Diagnostics;

internal static class UiBenchmarkTrace
{
    [ThreadStatic] private static int _depth;
    [ThreadStatic] private static int? _windowIdentity;

    internal static Scope Begin(int? windowIdentity, string phase)
    {
        if (windowIdentity is null || !UiBenchmarkTraceSource.Log.IsEnabled()) return default;
        int? priorWindowIdentity = _windowIdentity;
        int depth = ++_depth;
        long startedAt = Stopwatch.GetTimestamp();
        _windowIdentity = windowIdentity;
        return new Scope(windowIdentity.Value, phase, startedAt, depth, priorWindowIdentity);
    }

    internal static StylePassTiming? BeginStylePassTiming()
    {
        int? windowIdentity = _windowIdentity;
        return windowIdentity is null || !UiBenchmarkTraceSource.Log.IsEnabled()
            ? null
            : new StylePassTiming(windowIdentity.Value, _depth);
    }

    internal static void InitialInvalidationMarker(int? windowIdentity, int invalidationMask)
    {
        if (windowIdentity is null || !UiBenchmarkTraceSource.Log.IsEnabled()) return;
        string marker = string.Create(CultureInfo.InvariantCulture,
            $"layout.marker.initial invalidation=0x{invalidationMask:X8}");
        WriteMarker(windowIdentity.Value, marker);
    }

    internal static void LayoutCommitMarker(int? windowIdentity, int remainingInvalidationMask, bool versionGuardPreventedClearing)
    {
        if (windowIdentity is null || !UiBenchmarkTraceSource.Log.IsEnabled()) return;
        string marker = string.Create(CultureInfo.InvariantCulture,
            $"layout.marker.commit remainingInvalidation=0x{remainingInvalidationMask:X8} versionGuardPreventedClearing={versionGuardPreventedClearing}");
        WriteMarker(windowIdentity.Value, marker);
    }

    private static void WriteMarker(int windowIdentity, string marker)
    {
        try { UiBenchmarkTraceSource.Log.Phase(windowIdentity, marker, Stopwatch.GetTimestamp(), 0, _depth); }
        catch { }
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly int _windowIdentity;
        private readonly string? _phase;
        private readonly long _startedAt;
        private readonly int _depth;
        private readonly int? _priorWindowIdentity;

        internal Scope(int windowIdentity, string phase, long startedAt, int depth, int? priorWindowIdentity)
        { _windowIdentity = windowIdentity; _phase = phase; _startedAt = startedAt; _depth = depth; _priorWindowIdentity = priorWindowIdentity; }

        public void Dispose()
        {
            if (_phase is null) return;
            long finishedAt = Stopwatch.GetTimestamp();
            try
            {
                UiBenchmarkTraceSource.Log.Phase(_windowIdentity, _phase, finishedAt,
                    finishedAt - _startedAt, _depth);
            }
            catch { }
            finally
            {
                UiBenchmarkTrace._depth--;
                UiBenchmarkTrace._windowIdentity = _priorWindowIdentity;
            }
        }
    }

    internal sealed class StylePassTiming : IDisposable
    {
        private readonly int _windowIdentity;
        private readonly int _depth;
        private readonly long _startedAt;
        private long _stageStartedAt;
        private long _discoveryTicks;
        private long _matchingTicks;
        private long _resolvePublishTicks;
        private long _snapshotProofTicks;
        private StylePassStage _stage;
        private bool _completed;

        internal StylePassTiming(int windowIdentity, int depth)
        {
            _windowIdentity = windowIdentity;
            _depth = depth;
            _startedAt = Stopwatch.GetTimestamp();
            _stage = StylePassStage.Discovery;
            _stageStartedAt = _startedAt;
        }

        internal void SetStage(StylePassStage stage)
        {
            long now = Stopwatch.GetTimestamp();
            AddTicks(_stage, now - _stageStartedAt);
            _stage = stage;
            _stageStartedAt = now;
        }

        internal void Complete() => _completed = true;

        public void Dispose()
        {
            long finishedAt = Stopwatch.GetTimestamp();
            AddTicks(_stage, finishedAt - _stageStartedAt);
            try
            {
                UiBenchmarkTraceSource.Log.StylePassTotals(_windowIdentity, finishedAt,
                    finishedAt - _startedAt, _discoveryTicks, _matchingTicks,
                    _resolvePublishTicks, _snapshotProofTicks, _completed ? 1 : 0, _depth);
            }
            catch { }
        }

        private void AddTicks(StylePassStage stage, long ticks)
        {
            switch (stage)
            {
                case StylePassStage.Discovery: _discoveryTicks += ticks; break;
                case StylePassStage.Matching: _matchingTicks += ticks; break;
                case StylePassStage.ResolvePublish: _resolvePublishTicks += ticks; break;
                case StylePassStage.SnapshotProof: _snapshotProofTicks += ticks; break;
            }
        }
    }

    internal enum StylePassStage
    {
        Discovery,
        Matching,
        ResolvePublish,
        SnapshotProof
    }
}

[EventSource(Name = "Gubb-BenchmarkWorkTrace")]
internal sealed class UiBenchmarkTraceSource : EventSource
{
    internal static readonly UiBenchmarkTraceSource Log = new();

    private UiBenchmarkTraceSource() { }

    [Event(1, Level = EventLevel.Verbose)]
    public void Phase(int windowIdentity, string phase, long timestamp, long duration, int depth)
    {
        if (IsEnabled()) WriteEvent(1, windowIdentity, phase, timestamp, duration, depth);
    }

    [Event(2, Level = EventLevel.Verbose)]
    public void StylePassTotals(int windowIdentity, long timestamp, long totalTicks,
        long discoveryTicks, long matchingTicks, long resolvePublishTicks, long snapshotProofTicks,
        int completed, int depth)
    {
        if (IsEnabled()) WriteEvent(2, windowIdentity, timestamp, totalTicks, discoveryTicks,
            matchingTicks, resolvePublishTicks, snapshotProofTicks, completed, depth);
    }
}
