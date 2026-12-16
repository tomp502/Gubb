using Gubb.Controls;
using Gubb.Hosting.Vulkan;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class HostedVulkanReservationContractTests
{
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
