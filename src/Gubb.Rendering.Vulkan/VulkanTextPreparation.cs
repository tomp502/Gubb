using Gubb.TextLayout;

namespace Gubb.Rendering.Vulkan;

// The Vulkan wrapper keeps its existing default provider and ownership contract.
internal sealed class VulkanTextPreparation : TextPreparation
{
    internal new ITextProvider TextProvider { get; }

    internal VulkanTextPreparation() : this(new HarfBuzzFreeTypeTextProvider()) { }

    private VulkanTextPreparation(ITextProvider provider) : base(provider) => TextProvider = provider;
}
