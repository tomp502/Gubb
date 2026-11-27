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

    private static HostedVulkanControl CreateControl() => new(_ => { }, _ => { }, _ => { });
}
