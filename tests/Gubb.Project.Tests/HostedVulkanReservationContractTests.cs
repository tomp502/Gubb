using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Rendering.Vulkan;
using NUnit.Framework;
using Silk.NET.Vulkan;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class HostedVulkanReservationContractTests
{
    [Test]
    public void VulkanHandleIsReturnedOnlyAfterSuccessfulCreation()
    {
        var handle = new SwapchainKHR(123);

        Assert.That(VulkanRenderer.CheckHandle(Result.Success, handle, "create swapchain"), Is.EqualTo(handle));

        VulkanRenderer.VulkanFailure failure = Assert.Throws<VulkanRenderer.VulkanFailure>(
            () => VulkanRenderer.CheckHandle(Result.ErrorDeviceLost, handle, "create swapchain"))!;
        Assert.That(failure.Result, Is.EqualTo(Result.ErrorDeviceLost));
    }

    [Test]
    public void ReservationRejectsDuplicatesAndWrongOwnerThenCanBeReleasedIdempotently()
    {
        var control = CreateControl();
        var other = CreateControl();
        FixedHostedVulkanBinding reservation = control.Reserve();
        Assert.That(reservation.ContinuousControl, Is.SameAs(control));
        Assert.DoesNotThrow(() => reservation.ValidateAttachment(control));
        Assert.Throws<InvalidOperationException>(() => reservation.ValidateAttachment(other));
        Assert.Throws<InvalidOperationException>(() => control.Reserve());
        reservation.ReleaseReservation();
        reservation.ReleaseReservation();
        Assert.Throws<InvalidOperationException>(() => reservation.ValidateAttachment(control));
        Assert.DoesNotThrow(() => control.Reserve().ReleaseReservation());
    }

    [Test]
    public void DisposedControlCannotBeReserved()
    {
        var control = CreateControl();
        control.Dispose();
        Assert.Throws<ObjectDisposedException>(() => control.Reserve());
    }

    [Test]
    public void DrawableLossSuspendsCanvasAndDropsStaleOrSealedWakes()
    {
        var control = new VulkanCanvasControl(_ => { }, _ => { }, _ => { });
        FixedVulkanCanvasBinding binding = control.Reserve();
        int wakeCount = 0;
        int invalidationCount = 0;
        int suspensionCount = 0;
        var queue = new WindowPostQueue(() => { wakeCount++; return true; });
        binding.Connect(new UiPostHandle(queue), () => invalidationCount++);
        binding.SetSuspend(() => suspensionCount++);
        binding.Attach();
        binding.SetDrawable(true);

        try
        {
            Assert.That(binding.IsActive, Is.True);
            binding.Registration.ImageReady?.Invoke();
            Assert.That(wakeCount, Is.EqualTo(1));
            Assert.That(queue.HasPending, Is.True);

            binding.SetDrawable(false);
            binding.SetDrawable(false);
            Assert.That(binding.IsDrawable, Is.False);
            Assert.That(suspensionCount, Is.EqualTo(1), "drawable loss invokes the callback installed by the render session");
            queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
            Assert.That(invalidationCount, Is.Zero, "an image-ready wake from before drawable loss is discarded");

            binding.SetDrawable(true);
            Assert.That(binding.IsActive, Is.True);
            binding.Registration.ImageReady?.Invoke();
            Assert.That(wakeCount, Is.EqualTo(2), "the resumed canvas accepts new renderer work");
            queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
            Assert.That(invalidationCount, Is.EqualTo(1));

            binding.Suspend();
            Assert.That(binding.IsActive, Is.False);
            Assert.That(suspensionCount, Is.EqualTo(2), "detaching the canvas suspends its current renderer");
            binding.Registration.ImageReady?.Invoke();
            Assert.That(wakeCount, Is.EqualTo(2), "detached canvas work cannot queue an invalidation");

            binding.Attach();
            Assert.That(binding.IsActive, Is.True);
            binding.Registration.ImageReady?.Invoke();
            Assert.That(queue.HasPending, Is.True);
            binding.SealWake();
            queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
            binding.SetDrawable(false);
            Assert.That(invalidationCount, Is.EqualTo(1), "a queued wake cannot invalidate after the window closes");
            Assert.That(suspensionCount, Is.EqualTo(2), "a sealed binding does not call its retired renderer");
        }
        finally
        {
            binding.ReleaseReservation();
        }
    }

    [Test]
    public void Pointer_admission_detects_the_dispatched_override_not_a_same_named_overload()
    {
        var overload = new PointerPressOverload();
        var overrideMethod = new PointerPressOverride();

        Assert.That(((IControlPointerGestureTarget)overload).HasPointerPressedHandler, Is.False);
        Assert.That(((IControlPointerGestureTarget)overrideMethod).HasPointerPressedHandler, Is.True);
    }

    private static HostedVulkanControl CreateControl() => new(_ => { }, _ => { }, _ => { });

    private sealed class PointerPressOverload() : HostedVulkanControl(_ => { }, _ => { }, _ => { })
    {
        private void OnPointerPressed(int count) { }
    }

    private sealed class PointerPressOverride() : HostedVulkanControl(_ => { }, _ => { }, _ => { })
    {
        protected override void OnPointerPressed(HostedVulkanPointerEventArgs args) { }
    }
}
