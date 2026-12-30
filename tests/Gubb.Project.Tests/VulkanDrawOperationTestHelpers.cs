using Gubb.Drawing;
using Gubb.Rendering.Vulkan;

namespace Gubb.Project.Tests;

internal static class VulkanDrawOperationTestHelpers
{
    internal static IEnumerable<VulkanDrawOperation> Fills(this IEnumerable<VulkanDrawOperation> operations) =>
        operations.Where(operation => operation.Kind == VulkanDrawKind.Fill);

    internal static IEnumerable<VulkanDrawPayloadView<T>> Payloads<T>(
        this IEnumerable<VulkanDrawOperation> operations) where T : VulkanDrawPayload =>
        operations.Where(operation => operation.Payload is T)
            .Select(operation => new VulkanDrawPayloadView<T>(operation, (T)operation.Payload!));
}

internal readonly record struct VulkanDrawPayloadView<T>(VulkanDrawOperation Operation, T Payload)
    where T : VulkanDrawPayload
{
    internal PixelBounds Bounds => Operation.Bounds;
    internal PixelBounds Clip => Operation.Clip;
    internal RoundedBoxContour? RoundedClip => Operation.RoundedClip;
}
