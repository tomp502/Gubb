namespace Gubb.Rendering.Vulkan;

internal sealed class VulkanHostedCallbackException(Exception innerException)
    : InvalidOperationException("A hosted Vulkan control callback failed.", innerException);
