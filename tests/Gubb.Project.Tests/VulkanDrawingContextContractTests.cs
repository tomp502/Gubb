using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class VulkanDrawingContextContractTests
{
    [Test]
    public void RecordedOperationsApplyScaleOriginAndControlClip()
    {
        using var context = new VulkanDrawingContext(2, 1, 2, new LogicalBounds(0, 0, 100, 100));
        using (context.BeginControl(new LogicalBounds(10, 10, 20, 20), new LogicalBounds(10, 10, 10, 20)))
        {
            context.FillRectangle(new LogicalBounds(1, 2, 10, 10), new RgbColor(20, 40, 60));
            context.DrawText("first\nignored", null, 8, new RgbColor(1, 2, 3), new LogicalBounds(0, 0, 20, 20));
        }

        Assert.That(context.Operations, Has.Count.EqualTo(2));
        VulkanFill fill = (VulkanFill)context.Operations[0];
        Assert.That(fill.Area, Is.EqualTo(new PixelBounds(24, 28, 20, 20)));
        Assert.That(fill.Clipping, Is.EqualTo(new PixelBounds(22, 24, 20, 40)));
        VulkanText text = (VulkanText)context.Operations[1];
        Assert.That(text.Text, Is.EqualTo("first"));
        Assert.That(text.FontSize, Is.EqualTo(16));
        Assert.That(text.Clipping, Is.EqualTo(new PixelBounds(22, 24, 20, 40)));
    }

    [Test]
    public void EmptyClippedOperationsAreOmittedAndDrawingOutsideScopeIsRejected()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 5, 5));
        Assert.Throws<InvalidOperationException>(() => context.FillRectangle(new LogicalBounds(0, 0, 1, 1), RgbColor.White));
        using (context.BeginControl(new LogicalBounds(0, 0, 5, 5)))
            context.DrawText("outside", null, 8, RgbColor.White, new LogicalBounds(8, 8, 1, 1));
        Assert.That(context.Operations, Is.Empty);
    }

    [Test]
    public void FillAndRoundedBoxCullDisjointAndTouchingAreasButKeepOriginalPartialAreasAndOrder()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 100));
        LogicalBounds bounds = new(10, 10, 20, 20);
        using (context.BeginControl(bounds))
        {
            context.FillRectangle(new LogicalBounds(-5, 12, 15, 4), RgbColor.White); // partial left
            context.DrawRoundedBox(new LogicalBounds(20, 12, 5, 4), 2, null, 1, RgbColor.White, null); // touches right
            context.DrawRoundedBox(new LogicalBounds(12, -5, 4, 15), 2, null, 1, RgbColor.White, null); // partial top
            context.FillRectangle(new LogicalBounds(12, 20, 4, 5), RgbColor.White); // touches bottom
            context.FillRectangle(new LogicalBounds(21, 12, 4, 4), RgbColor.White); // disjoint x
            context.DrawRoundedBox(new LogicalBounds(12, 21, 4, 4), 2, null, 1, RgbColor.White, null); // disjoint y
            context.DrawRoundedBox(new LogicalBounds(15, 15, 10, 10), 2, null, 1, RgbColor.White, null); // partial right/bottom
        }

        Assert.That(context.Operations, Has.Count.EqualTo(3));
        VulkanFill left = (VulkanFill)context.Operations[0];
        Assert.That(left.Area, Is.EqualTo(new PixelBounds(5, 22, 15, 4)));
        Assert.That(left.Clipping, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
        VulkanRoundedBox top = (VulkanRoundedBox)context.Operations[1];
        Assert.That(top.Area, Is.EqualTo(new PixelBounds(22, 5, 4, 15)));
        Assert.That(top.Clipping, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
        VulkanRoundedBox corner = (VulkanRoundedBox)context.Operations[2];
        Assert.That(corner.Area, Is.EqualTo(new PixelBounds(25, 25, 10, 10)));
        Assert.That(corner.Clipping, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
    }
}
