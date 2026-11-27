using System.Diagnostics.Tracing;

namespace Gubb.Rendering.Vulkan;

[EventSource(Name = "Gubb-VulkanCanvasTrace")]
internal sealed class VulkanCanvasTraceSource : EventSource
{
    internal static readonly VulkanCanvasTraceSource Log = new();

    private VulkanCanvasTraceSource() { }

    [Event(1, Level = EventLevel.Informational)]
    public void Retired(long submissions, long fenceCompletions, long replacements, int maximumPending, int slots)
    {
        if (IsEnabled()) WriteEvent(1, new object?[] { submissions, fenceCompletions, replacements, maximumPending, slots });
    }
}
