using Gubb.Controls;
using Gubb.Hosting.Vulkan;
using Gubb.Paint;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class PaintManagedConformanceTests
{
    [Test]
    public void Snapshot_isolation_holds_for_pixels_and_revision()
    {
        using var application = new PaintApplication(useGdi: false);
        PaintVulkanSnapshot first = application.CaptureSnapshot();
        first.Pixels[0] = 0;
        PaintVulkanSnapshot second = application.CaptureSnapshot();

        Assert.That(first.Revision, Is.Zero);
        Assert.That(second.Revision, Is.Zero);
        Assert.That(first.Pixels, Has.Length.EqualTo(512 * 384));
        Assert.That(second.Pixels[0], Is.EqualTo(0x00ffffffu));
        Assert.That(second.Pixels.All(pixel => pixel == 0x00ffffffu), Is.True);
    }

    [Test]
    public void Managed_retained_pointer_stroke_changes_pixels_and_clear_button_restores_white()
    {
        using var application = new PaintApplication(useGdi: false);
        HostedVulkanControl canvas = Descendants(application.Root).OfType<HostedVulkanControl>().Single();
        var gesture = (IControlPointerGestureTarget)canvas;
        Button clear = Descendants(application.Root).OfType<Button>().Single(button => button.Id == "clear");
        Label status = Descendants(application.Root).OfType<Label>().Single(label => label.Id == "status");

        gesture.RaisePointerPressed(30, 40);
        gesture.RaisePointerReleased(30, 40);
        PaintVulkanSnapshot stroke = application.CaptureSnapshot();
        Assert.That(stroke.Revision, Is.GreaterThan(0));
        Assert.That(stroke.Pixels.Any(pixel => pixel != 0x00ffffffu), Is.True);

        clear.DispatchClick();
        PaintVulkanSnapshot cleared = application.CaptureSnapshot();
        Assert.That(cleared.Revision, Is.GreaterThan(stroke.Revision));
        Assert.That(cleared.Pixels.All(pixel => pixel == 0x00ffffffu), Is.True);
        Assert.That(status.Text, Is.EqualTo("Canvas cleared"));
    }

    [Test]
    public void Out_of_bounds_press_and_cancelled_gesture_do_not_continue_a_stroke()
    {
        using var application = new PaintApplication(useGdi: false);
        HostedVulkanControl canvas = Descendants(application.Root).OfType<HostedVulkanControl>().Single();
        var gesture = (IControlPointerGestureTarget)canvas;

        gesture.RaisePointerPressed(-1, 20);
        Assert.That(application.CaptureSnapshot().Revision, Is.Zero);
        gesture.RaisePointerPressed(20, 20);
        long pressedRevision = application.CaptureSnapshot().Revision;
        gesture.RaisePointerCancelled();
        gesture.RaisePointerMoved(24, 20);
        PaintVulkanSnapshot afterCancel = application.CaptureSnapshot();

        Assert.That(afterCancel.Revision, Is.EqualTo(pressedRevision));
        Assert.That(afterCancel.Pixels.Any(pixel => pixel != 0x00ffffffu), Is.True);
    }

    private static IEnumerable<UiNode> Descendants(UiNode root)
    {
        yield return root;
        foreach (UiNode child in root.Children)
            foreach (UiNode descendant in Descendants(child)) yield return descendant;
    }
}
