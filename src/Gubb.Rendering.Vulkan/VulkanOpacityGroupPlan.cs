using Gubb.Drawing;
using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal static class VulkanOpacityGroupPlan
{
    internal readonly record struct MemoryLayout(ulong Size, uint MemoryTypeBits, ulong[] Offsets);
    internal readonly record struct Item(int OperationIndex, Group? Group);

    internal sealed class Group(VulkanBlurGroupBegin? blur, float opacity,
        PixelBounds visibleBounds, PixelBounds sourceBounds)
    {
        internal VulkanBlurGroupBegin? Blur { get; } = blur;
        internal float Opacity { get; } = opacity;
        internal ShapeContour? ShapeClip { get; init; }
        internal PixelBounds VisibleBounds { get; } = visibleBounds;
        internal PixelBounds SourceBounds { get; } = sourceBounds;
        internal bool IsRootLevel { get; set; }
        internal List<Item> Items { get; } = [];
        internal List<Item>? BackdropItems { get; set; }
        internal int BackdropPrefixCount { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? Target { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? ShapeMaskTarget { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? FilterXTarget { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? FilterYTarget { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? BackdropTarget { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? BackdropXTarget { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget? BackdropYTarget { get; set; }
        internal RoundedBoxContour? BackdropPanel { get; set; }
        internal PixelBounds BackdropSampleBounds { get; set; }
        internal VulkanPaintResources.VulkanOpacityTarget CompositeTarget =>
            FilterYTarget ?? FilterXTarget ?? Target!;
        internal VulkanPaintResources.VulkanOpacityTarget BackdropCompositeTarget =>
            BackdropYTarget ?? BackdropXTarget ?? BackdropTarget!;
    }

    internal static List<Item> Create(IReadOnlyList<VulkanDrawOperation> operations, PixelBounds viewport)
    {
        var roots = new List<Item>();
        var stack = new Stack<Group>();
        for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
        {
            VulkanDrawOperation operation = operations[operationIndex];
            if (operation.Payload is VulkanOpacityGroupBegin or VulkanBlurGroupBegin)
            {
                Group? parent = stack.TryPeek(out Group? currentParent) ? currentParent : null;
                PixelBounds parentBounds = parent?.SourceBounds ?? viewport;
                var transform = operation.DisplayTransform;
                PixelBounds bounds = VulkanPaintResources.MapPixelBounds(operation.Bounds, transform);
                PixelBounds clip = VulkanPaintResources.GetProjectedClip(operation);
                PixelBounds visibleBounds = PixelBounds.Intersect(bounds, PixelBounds.Intersect(clip, parentBounds));
                var blurMarker = operation.Payload as VulkanBlurGroupBegin;
                var opacityMarker = operation.Payload as VulkanOpacityGroupBegin;
                PixelBounds sourceBounds = blurMarker?.SourceBounds is { } requestedSource
                    ? VulkanPaintResources.MapPixelBounds(requestedSource, transform)
                    : visibleBounds;
                sourceBounds = Union(sourceBounds, visibleBounds);

                float opacity = opacityMarker?.Opacity ?? blurMarker!.Opacity;
                var group = new Group(blurMarker, opacity, visibleBounds, sourceBounds)
                {
                    IsRootLevel = parent is null,
                    ShapeClip = opacityMarker?.ShapeContour?.Map(transform.ScaleX, transform.ScaleY,
                        transform.TranslateX, transform.TranslateY)
                };

                List<Item> siblings = parent?.Items ?? roots;
                if (blurMarker is { } blur && (blur.BackdropX > 0 || blur.BackdropY > 0))
                {
                    group.BackdropItems = siblings;
                    group.BackdropPrefixCount = siblings.Count;
                    RoundedBoxContour panel = blur.Panel.Map(transform);
                    group.BackdropPanel = panel;
                    PixelBounds panelBounds = new((float)panel.Bounds.X, (float)panel.Bounds.Y,
                        (float)panel.Bounds.Width, (float)panel.Bounds.Height);
                    PixelBounds backdropClip = blur.BackdropClip is { } requestedBackdropClip
                        ? VulkanPaintResources.MapPixelBounds(requestedBackdropClip, transform)
                        : viewport;
                    backdropClip = PixelBounds.Intersect(backdropClip, viewport);
                    PixelBounds backdropSample = PixelBounds.Intersect(RoundOut(panelBounds),
                        PixelBounds.Intersect(RoundOut(visibleBounds), RoundOut(backdropClip)));
                    group.BackdropSampleBounds = backdropSample;
                    if (HasHostedCallbackIntersecting(operations, siblings, backdropSample))
                        throw new NotSupportedException("A hosted Vulkan control intersects a backdrop blur sample region.");
                }
                AddItem(new Item(-1, group));
                stack.Push(group);
                continue;
            }
            if (operation.Payload is VulkanOpacityGroupEnd or VulkanBlurGroupEnd)
            {
                if (!stack.TryPop(out _))
                    throw new InvalidOperationException("The Vulkan opacity group operation stream has an unmatched end marker.");
                continue;
            }
            if (stack.Count != 0 && operation.Payload is VulkanHostedCallback)
                throw new NotSupportedException("Hosted Vulkan controls cannot be rendered inside an opacity group.");
            AddItem(new Item(operationIndex, null));
        }
        if (stack.Count != 0)
            throw new InvalidOperationException("The Vulkan opacity group operation stream has an unmatched begin marker.");
        RemoveEmptyGroups(roots);
        SetBackdropPrefixes(roots);
        return roots;

        void AddItem(Item item)
        {
            if (stack.TryPeek(out Group? current)) current.Items.Add(item);
            else roots.Add(item);
        }
    }

    private static bool HasHostedCallbackIntersecting(IReadOnlyList<VulkanDrawOperation> operations,
        IReadOnlyList<Item> items, PixelBounds sampleBounds)
    {
        for (int itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            Item item = items[itemIndex];
            if (item.Group is not null) continue;
            VulkanDrawOperation operation = operations[item.OperationIndex];
            if (operation.Payload is not VulkanHostedCallback) continue;
            PixelBounds hostedBounds = VulkanPaintResources.MapPixelBounds(operation.Bounds, operation.DisplayTransform);
            PixelBounds hostedClip = VulkanPaintResources.GetProjectedClip(operation);
            if (!PixelBounds.Intersect(hostedBounds, PixelBounds.Intersect(hostedClip, sampleBounds)).IsEmpty)
                return true;
        }
        return false;
    }

    private static PixelBounds RoundOut(PixelBounds bounds)
    {
        float left = (float)Math.Floor(bounds.X);
        float top = (float)Math.Floor(bounds.Y);
        float right = (float)Math.Ceiling(bounds.X + bounds.Width);
        float bottom = (float)Math.Ceiling(bounds.Y + bounds.Height);
        return new PixelBounds(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static PixelBounds Union(PixelBounds first, PixelBounds second)
    {
        if (first.IsEmpty) return second;
        if (second.IsEmpty) return first;
        float left = Math.Min(first.X, second.X);
        float top = Math.Min(first.Y, second.Y);
        float right = Math.Max(first.X + first.Width, second.X + second.Width);
        float bottom = Math.Max(first.Y + first.Height, second.Y + second.Height);
        return new(left, top, right - left, bottom - top);
    }

    internal static MemoryLayout CreateMemoryLayout(IReadOnlyList<MemoryRequirements> requirements)
    {
        if (requirements.Count == 0) return new(0, 0, []);

        var offsets = new ulong[requirements.Count];
        ulong size = 0;
        uint memoryTypeBits = uint.MaxValue;
        for (int index = 0; index < requirements.Count; index++)
        {
            MemoryRequirements requirement = requirements[index];
            if (requirement.Alignment == 0 || requirement.MemoryTypeBits == 0)
                throw new NotSupportedException("The Vulkan opacity image has no compatible memory requirements.");
            size = AlignUp(size, requirement.Alignment);
            offsets[index] = size;
            size = checked(size + requirement.Size);
            memoryTypeBits &= requirement.MemoryTypeBits;
        }
        if (memoryTypeBits == 0)
            throw new NotSupportedException("The Vulkan opacity images have no shared memory type.");
        return new(size, memoryTypeBits, offsets);
    }

    private static void RemoveEmptyGroups(List<Item> items)
    {
        for (int index = items.Count - 1; index >= 0; index--)
        {
            if (items[index].Group is not { } group) continue;
            RemoveEmptyGroups(group.Items);
            bool hasBackdrop = group.Blur is { } blur && (blur.BackdropX > 0 || blur.BackdropY > 0);
            if (group.VisibleBounds.IsEmpty || group.Items.Count == 0 && !hasBackdrop)
                items.RemoveAt(index);
        }
    }

    private static void SetBackdropPrefixes(List<Item> items)
    {
        for (int index = 0; index < items.Count; index++)
        {
            if (items[index].Group is not { } group) continue;
            if (group.BackdropItems is not null)
            {
                group.BackdropItems = items;
                group.BackdropPrefixCount = index;
            }
            SetBackdropPrefixes(group.Items);
        }
    }

    private static ulong AlignUp(ulong value, ulong alignment)
    {
        ulong remainder = value % alignment;
        return remainder == 0 ? value : checked(value + alignment - remainder);
    }
}
