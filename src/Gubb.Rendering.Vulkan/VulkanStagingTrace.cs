using System.Diagnostics.Tracing;

namespace Gubb.Rendering.Vulkan;

[EventSource(Name = "Gubb-VulkanStagingTrace")]
internal sealed class VulkanStagingTraceSource : EventSource
{
    internal static readonly VulkanStagingTraceSource Log = new();

    private VulkanStagingTraceSource() { }

    [Event(1, Level = EventLevel.Informational)]
    public void Receipt(string owner, string checkpoint, int livePairs, ulong nativeAllocationBytes,
        int recordedRasterUploads, int submittedRasterUploads, int completedRasterUploads)
    {
        if (IsEnabled())
            WriteEvent(1, new object?[] { owner, checkpoint, livePairs, nativeAllocationBytes,
                recordedRasterUploads, submittedRasterUploads, completedRasterUploads });
    }
}
