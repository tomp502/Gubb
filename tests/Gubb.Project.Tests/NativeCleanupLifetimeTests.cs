using Gubb.Proofs.Win32;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class NativeCleanupLifetimeTests
{
    [Test]
    public void WindowCleanupRetriesRetainedHandle() => Assert.That(NativeCleanupLifetimeCheck.RunWindowRetry(), Is.GreaterThan(0));

    [Test]
    public void ClassCleanupRetriesRetainedRegistration() => Assert.That(NativeCleanupLifetimeCheck.RunClassRetry(), Is.GreaterThan(0));

    [Test]
    public void FailedCleanupOwnerTrackingRetainsOnlyUnresolvedOwners() => Assert.That(NativeCleanupLifetimeCheck.RunFailedOwnerTracking(), Is.GreaterThan(0));

    [Test]
    public void UiContextCleanupRetryIsIdempotentAndOwnerThreadBound() => Assert.That(NativeCleanupLifetimeCheck.RunUiContextRetry(), Is.GreaterThan(0));

    [Test]
    public void GdiTextResourcesRetryWithoutReleasingTwice() => Assert.That(NativeCleanupLifetimeCheck.RunTextResourceRetries(), Is.GreaterThan(0));
}
