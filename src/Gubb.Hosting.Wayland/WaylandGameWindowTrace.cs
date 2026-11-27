using System.Diagnostics.Tracing;

namespace Gubb.Hosting.Wayland;

[EventSource(Name = "Gubb-WaylandGameWindowTrace")]
internal sealed class WaylandGameWindowTraceSource : EventSource
{
    internal static readonly WaylandGameWindowTraceSource Log = new();

    private WaylandGameWindowTraceSource() { }

    [Event(1, Level = EventLevel.Informational)]
    public void Requested(string frame)
    {
        if (IsEnabled()) WriteEvent(1, frame);
    }

    [Event(2, Level = EventLevel.Informational)]
    public void Configured(bool protocolAvailable, string configured, string effective, long generation, bool accepted)
    {
        if (IsEnabled()) WriteEvent(2, new object?[] { protocolAvailable, configured, effective, generation, accepted });
    }

    [Event(3, Level = EventLevel.Informational)]
    public void PresentQueued(long revision, long configure)
    {
        if (IsEnabled()) WriteEvent(3, new object?[] { revision, configure });
    }
}
