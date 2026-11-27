using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

// One retained registration per proof window, independent of visible drawing operations.
// Borrowed handles stay owned by Gubb. Callbacks must not submit, present or end the pass.
internal sealed class HostedVulkanRegistration(
    Action<HostedVulkanResources> create,
    Action<HostedVulkanDraw> draw,
    Action<HostedVulkanRelease> release)
{
    internal Action<HostedVulkanResources> Create { get; } = create ?? throw new ArgumentNullException(nameof(create));
    internal Action<HostedVulkanDraw> Draw { get; } = draw ?? throw new ArgumentNullException(nameof(draw));
    internal Action<HostedVulkanRelease> Release { get; } = release ?? throw new ArgumentNullException(nameof(release));
}

internal sealed record HostedVulkanResources(Vk Api, Instance Instance, PhysicalDevice PhysicalDevice, Device Device,
    RenderPass RenderPass, long Generation, Format ColourFormat, ColorSpaceKHR ColourSpace, SampleCountFlags Samples,
    uint Subpass, Extent2D PixelSize);
internal sealed record HostedVulkanDraw(HostedVulkanResources Resources, CommandBuffer CommandBuffer,
    Viewport Viewport, Rect2D Scissor, double Scale);
internal enum HostedVulkanReleaseReason { Retired, CreationFailed, DeviceLost }
internal sealed record HostedVulkanRelease(HostedVulkanResources Resources, HostedVulkanReleaseReason Reason);
internal enum VulkanRetirementState { Retired, Retained }
internal readonly record struct VulkanRetirementResult(VulkanRetirementState State, Exception? Error = null);
internal sealed class VulkanRetainedFailureException(Exception primary, Exception? cleanup)
    : AggregateException("Vulkan startup failed and dependent resources were retained.", primary,
        cleanup ?? new InvalidOperationException("Vulkan completion could not be established."));
