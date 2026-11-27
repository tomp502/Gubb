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
}
