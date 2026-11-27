using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;

namespace Gubb.Diagnostics;

internal static class UiBenchmarkTrace
{
    [ThreadStatic] private static int _depth;

    internal static Scope Begin(int? windowIdentity, string phase)
    {
        if (windowIdentity is null || !UiBenchmarkTraceSource.Log.IsEnabled()) return default;
        int depth = ++_depth;
        return new Scope(windowIdentity.Value, phase, Stopwatch.GetTimestamp(), depth);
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

        internal Scope(int windowIdentity, string phase, long startedAt, int depth)
        { _windowIdentity = windowIdentity; _phase = phase; _startedAt = startedAt; _depth = depth; }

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
            finally { UiBenchmarkTrace._depth--; }
        }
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
}
