using Gubb.Drawing;
using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal static class VulkanOpacityGroupPlan
{
    internal readonly record struct MemoryLayout(ulong Size, uint MemoryTypeBits, ulong[] Offsets);
    internal readonly record struct Item(VulkanDrawOperation? Operation, Group? Group);

    internal sealed class Group(VulkanDrawOperation marker, PixelBounds visibleBounds, PixelBounds sourceBounds)
    {
        internal VulkanDrawOperation Marker { get; } = marker;
        internal VulkanBlurGroupBegin? Blur => Marker as VulkanBlurGroupBegin;
        internal ShapeContour? ShapeClip => Marker is VulkanOpacityGroupBegin { ShapeContour: { } contour }
            ? contour.Map(Marker.DisplayTransform.ScaleX, Marker.DisplayTransform.ScaleY,
                Marker.DisplayTransform.TranslateX, Marker.DisplayTransform.TranslateY)
            : null;
        internal float Opacity => Marker is VulkanOpacityGroupBegin opacity ? opacity.Opacity : Blur!.Opacity;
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
        foreach (VulkanDrawOperation operation in operations)
        {
            if (operation is VulkanOpacityGroupBegin or VulkanBlurGroupBegin)
            {
                Group? parent = stack.TryPeek(out Group? currentParent) ? currentParent : null;
                PixelBounds parentBounds = parent?.SourceBounds ?? viewport;
                PixelBounds bounds = VulkanPaintResources.MapPixelBounds(operation.Bounds, operation.DisplayTransform);
                PixelBounds clip = VulkanPaintResources.GetProjectedClip(operation);
                PixelBounds visibleBounds = PixelBounds.Intersect(bounds, PixelBounds.Intersect(clip, parentBounds));
                PixelBounds sourceBounds = operation is VulkanBlurGroupBegin { SourceBounds: { } requestedSource }
                    ? VulkanPaintResources.MapPixelBounds(requestedSource, operation.DisplayTransform)
                    : visibleBounds;
                sourceBounds = Union(sourceBounds, visibleBounds);
                var group = new Group(operation, visibleBounds, sourceBounds);
                group.IsRootLevel = parent is null;
                List<Item> siblings = parent?.Items ?? roots;
                if (operation is VulkanBlurGroupBegin blur && (blur.BackdropX > 0 || blur.BackdropY > 0))
                {
                    group.BackdropItems = siblings;
                    group.BackdropPrefixCount = siblings.Count;
                    RoundedBoxContour panel = blur.Panel.Map(blur.DisplayTransform);
                    PixelBounds panelBounds = new((float)panel.Bounds.X, (float)panel.Bounds.Y,
                        (float)panel.Bounds.Width, (float)panel.Bounds.Height);
                    PixelBounds backdropClip = blur.BackdropClip is { } requestedBackdropClip
                        ? VulkanPaintResources.MapPixelBounds(requestedBackdropClip, blur.DisplayTransform)
                        : viewport;
                    backdropClip = PixelBounds.Intersect(backdropClip, viewport);
                    PixelBounds backdropSample = PixelBounds.Intersect(RoundOut(panelBounds),
                        PixelBounds.Intersect(RoundOut(visibleBounds), RoundOut(backdropClip)));
                    group.BackdropSampleBounds = backdropSample;
                    foreach (VulkanHostedCallback hosted in EnumerateOperations(siblings)
                        .OfType<VulkanHostedCallback>())
                    {
                        PixelBounds hostedBounds = VulkanPaintResources.MapPixelBounds(hosted.Bounds, hosted.DisplayTransform);
                        PixelBounds hostedClip = VulkanPaintResources.GetProjectedClip(hosted);
                        if (!PixelBounds.Intersect(hostedBounds, PixelBounds.Intersect(hostedClip, backdropSample)).IsEmpty)
                            throw new NotSupportedException("A hosted Vulkan control intersects a backdrop blur sample region.");
                    }
                }
                AddItem(new Item(null, group));
                stack.Push(group);
                continue;
            }
            if (operation is VulkanOpacityGroupEnd or VulkanBlurGroupEnd)
            {
                if (!stack.TryPop(out _))
                    throw new InvalidOperationException("The Vulkan opacity group operation stream has an unmatched end marker.");
                continue;
            }
            if (stack.Count != 0 && operation is VulkanHostedCallback)
                throw new NotSupportedException("Hosted Vulkan controls cannot be rendered inside an opacity group.");
            AddItem(new Item(operation, null));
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

    private static IEnumerable<VulkanDrawOperation> EnumerateOperations(IEnumerable<Item> items)
    {
        foreach (Item item in items)
        {
            if (item.Group is { } group)
            {
                foreach (VulkanDrawOperation operation in EnumerateOperations(group.Items))
                    yield return operation;
            }
            else if (item.Operation is { } operation)
                yield return operation;
        }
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
