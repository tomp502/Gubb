using System.Diagnostics.Tracing;

namespace Gubb.Rendering.Vulkan;

[EventSource(Name = "Gubb-VulkanSwapchainTrace")]
internal sealed class VulkanSwapchainTraceSource : EventSource
{
    internal static readonly VulkanSwapchainTraceSource Log = new();

    private VulkanSwapchainTraceSource() { }

    [Event(1, Level = EventLevel.Informational)]
    public void Created(long painterGeneration, long framebufferGeneration,
        long recreationElapsedTicks, long createElapsedTicks, uint width, uint height, int colourFormat)
    {
        if (IsEnabled())
            WriteEvent(1, new object?[] { painterGeneration, framebufferGeneration,
                recreationElapsedTicks, createElapsedTicks, width, height, colourFormat });
    }
}
